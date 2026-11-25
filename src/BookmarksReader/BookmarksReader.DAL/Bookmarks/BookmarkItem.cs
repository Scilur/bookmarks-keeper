using System.Text.Json;

namespace BookmarksReader.DAL.Bookmarks;

/// <summary>
/// A node of the bookmarks tree: a folder (has a <c>children</c> array) or a link (has a <c>url</c>).
/// </summary>
/// <remarks>
/// An instance is a thin wrapper over <see cref="JsonElement"/>: property values are read from the
/// JSON on access, child nodes are created on the first access to <see cref="Children"/>, and paths
/// are computed only when actually requested. A file of hundreds of megabytes therefore does not
/// turn into an equally large object graph: only the part that was really walked gets materialized.
/// </remarks>
public sealed class BookmarkItem
{
    internal const string ChildrenPropertyName = "children";
    internal const string TitlePropertyName = "title";
    internal const string UrlPropertyName = "url";

    private readonly JsonElement _element;
    private readonly string? _rootJsonPath;
    private readonly string? _rootDisplayPath;
    private IReadOnlyList<BookmarkItem>? _children;
    private string? _jsonPath;
    private string? _displayPath;

    internal BookmarkItem(
        JsonElement element,
        BookmarkItem? parent,
        int indexInParent,
        string? rootJsonPath = null,
        string? rootDisplayPath = null,
        string? rootKey = null)
    {
        _element = element;
        _rootJsonPath = rootJsonPath;
        _rootDisplayPath = rootDisplayPath;
        Parent = parent;
        IndexInParent = indexInParent;
        Depth = parent is null ? 0 : parent.Depth + 1;
        RootKey = rootKey;
    }

    /// <summary>The source JSON element of the node, giving access to arbitrary properties of the format.</summary>
    public JsonElement Json => _element;

    /// <summary>Kind of the node's JSON value (for a well-formed file — <see cref="JsonValueKind.Object"/>).</summary>
    public JsonValueKind Kind => _element.ValueKind;

    /// <summary>Parent folder; <see langword="null"/> for root nodes.</summary>
    public BookmarkItem? Parent { get; }

    /// <summary>Position within the parent's <c>children</c> array.</summary>
    public int IndexInParent { get; }

    /// <summary>Depth in the tree: 0 for root nodes.</summary>
    public int Depth { get; }

    /// <summary>
    /// Name of the branch in the <c>roots</c> object (Chrome's native file format: <c>bookmark_bar</c>,
    /// <c>other</c>, <c>synced</c>); <see langword="null"/> for the other root shapes.
    /// </summary>
    public string? RootKey { get; }

    /// <summary>Path in the JSON, for example <c>$[0].children[3].children[1]</c>.</summary>
    public string JsonPath => _jsonPath ??= _rootJsonPath
        ?? (Parent is null ? "$" : $"{Parent.JsonPath}.{ChildrenPropertyName}[{IndexInParent}]");

    /// <summary>Path made of titles, for example <c>/Bookmarks bar/IDEAS</c>.</summary>
    public string DisplayPath => _displayPath ??= _rootDisplayPath
        ?? CombineDisplayPath(Parent?.DisplayPath, Title);

    public string? Id => GetString("id");

    public string? ParentId => GetString("parentId");

    public string? Title => GetString(TitlePropertyName);

    public string? Url => GetString(UrlPropertyName);

    /// <summary>The <c>type</c> field, if the format has one (Chrome exports usually do not).</summary>
    public string? Type => GetString("type");

    /// <summary>Kind of the browser's root folder: <c>bookmarks-bar</c>, <c>other</c>, <c>synced</c>.</summary>
    public string? FolderType => GetString("folderType");

    public int? Index => GetInt32("index");

    public bool? Syncing => GetBoolean("syncing");

    /// <summary>Time the item was added, in Unix milliseconds (the way Chrome stores it).</summary>
    public long? DateAddedMilliseconds => GetInt64("dateAdded");

    /// <summary>Time the item was added; <see langword="null"/> if the field is missing or out of range.</summary>
    public DateTimeOffset? DateAdded => FromUnixMilliseconds(DateAddedMilliseconds);

    public long? DateGroupModifiedMilliseconds => GetInt64("dateGroupModified");

    public DateTimeOffset? DateGroupModified => FromUnixMilliseconds(DateGroupModifiedMilliseconds);

    /// <summary>The node has a <c>children</c> array (a folder, including an empty one).</summary>
    public bool IsFolder =>
        _element.ValueKind == JsonValueKind.Object &&
        _element.TryGetProperty(ChildrenPropertyName, out var children) &&
        children.ValueKind == JsonValueKind.Array;

    /// <summary>The node has a non-empty <c>url</c> (a bookmark).</summary>
    public bool IsLink =>
        TryGetProperty(UrlPropertyName, out var url) &&
        url.ValueKind == JsonValueKind.String &&
        url.GetString() is { Length: > 0 };

    public bool HasChildren => ChildCount > 0;

    /// <summary>Number of child nodes, without materializing them.</summary>
    public int ChildCount
    {
        get
        {
            if (_children is not null)
            {
                return _children.Count;
            }

            return _element.ValueKind == JsonValueKind.Object &&
                   _element.TryGetProperty(ChildrenPropertyName, out var children) &&
                   children.ValueKind == JsonValueKind.Array
                ? children.GetArrayLength()
                : 0;
        }
    }

    /// <summary>
    /// Child nodes. Built once on the first access; an empty list for a link.
    /// </summary>
    public IReadOnlyList<BookmarkItem> Children
    {
        get
        {
            if (_children is not null)
            {
                return _children;
            }

            var childCount = ChildCount;
            if (childCount == 0)
            {
                return _children = Array.Empty<BookmarkItem>();
            }

            var list = new List<BookmarkItem>(childCount);
            var index = 0;

            foreach (var childElement in _element.GetProperty(ChildrenPropertyName).EnumerateArray())
            {
                list.Add(new BookmarkItem(childElement, this, index));
                index++;
            }

            return _children = list;
        }
    }

    /// <summary>Child node at the given position.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is out of range.</exception>
    public BookmarkItem this[int index] => Children[index];

    /// <summary>All descendants in depth-first order, excluding the node itself.</summary>
    public IEnumerable<BookmarkItem> Descendants()
    {
        var stack = new Stack<BookmarkItem>();
        for (var i = ChildCount - 1; i >= 0; i--)
        {
            stack.Push(Children[i]);
        }

        while (stack.Count > 0)
        {
            var item = stack.Pop();
            yield return item;

            for (var i = item.ChildCount - 1; i >= 0; i--)
            {
                stack.Push(item.Children[i]);
            }
        }
    }

    /// <summary>The node's property as is, for fields that the typed API does not expose.</summary>
    public bool TryGetProperty(string propertyName, out JsonElement value)
    {
        if (_element.ValueKind == JsonValueKind.Object)
        {
            return _element.TryGetProperty(propertyName, out value);
        }

        value = default;
        return false;
    }

    public string? GetString(string propertyName) =>
        TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public long? GetInt64(string propertyName) =>
        TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var number)
            ? number
            : null;

    public int? GetInt32(string propertyName) =>
        TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number)
            ? number
            : null;

    public bool? GetBoolean(string propertyName) =>
        TryGetProperty(propertyName, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    public override string ToString() =>
        string.IsNullOrEmpty(Title) ? DisplayPath : Title!;

    internal static bool TryReadString(JsonElement element, string propertyName, out string? value)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(propertyName, out var property) &&
            property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString();
            return !string.IsNullOrWhiteSpace(value);
        }

        value = null;
        return false;
    }

    internal static string CombineDisplayPath(string? parentPath, string? title)
    {
        var segment = string.IsNullOrWhiteSpace(title) ? string.Empty : title!.Trim();

        if (string.IsNullOrEmpty(parentPath))
        {
            return segment.Length == 0 ? "/" : "/" + segment;
        }

        return segment.Length == 0 ? parentPath : parentPath.TrimEnd('/') + "/" + segment;
    }

    private static DateTimeOffset? FromUnixMilliseconds(long? milliseconds)
    {
        if (milliseconds is not { } value)
        {
            return null;
        }

        // Bounds of DateTimeOffset.FromUnixTimeMilliseconds: 0001-01-01 .. 9999-12-31.
        if (value is < -62_135_596_800_000 or > 253_402_300_799_999)
        {
            return null;
        }

        return DateTimeOffset.FromUnixTimeMilliseconds(value);
    }
}
