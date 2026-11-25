using System.Text.Json;

namespace BookmarksReader.DAL.Bookmarks;

/// <summary>
/// A parsed bookmarks file: the root nodes plus access to the original JSON.
/// </summary>
/// <remarks>
/// The instance owns a <see cref="JsonDocument"/> and must therefore be disposed
/// (<see langword="using"/>); after <see cref="Dispose"/> any node access throws
/// <see cref="ObjectDisposedException"/>.
/// </remarks>
public sealed class BookmarksData : IDisposable
{
    private readonly JsonDocument _document;
    private Dictionary<string, BookmarkItem>? _byId;
    private int? _totalCount;
    private bool _disposed;

    private BookmarksData(JsonDocument document, IReadOnlyList<BookmarkItem> roots)
    {
        _document = document;
        Roots = roots;
    }

    /// <summary>
    /// Metadata of the file this model was read from, or <see langword="null"/> when the model was
    /// built from a stream that carries no source information.
    /// </summary>
    public BookmarksSource? Source { get; internal set; }

    /// <summary>The root JSON element of the file, as is.</summary>
    public JsonElement Root => _document.RootElement;

    /// <summary>Root nodes: the elements of the top-level array.</summary>
    public IReadOnlyList<BookmarkItem> Roots { get; }

    public int RootCount => Roots.Count;

    public BookmarkItem this[int index] => Roots[index];

    /// <summary>Total number of nodes (folders and links), including the root ones.</summary>
    public int TotalCount => _totalCount ??= EnumerateAll().Count();

    /// <summary>All nodes in depth-first order (a parent precedes its children).</summary>
    public IEnumerable<BookmarkItem> EnumerateAll()
    {
        var stack = new Stack<BookmarkItem>();
        for (var i = Roots.Count - 1; i >= 0; i--)
        {
            stack.Push(Roots[i]);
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

    /// <summary>All folders, including empty ones.</summary>
    public IEnumerable<BookmarkItem> Folders => EnumerateAll().Where(item => item.IsFolder);

    /// <summary>All links.</summary>
    public IEnumerable<BookmarkItem> Links => EnumerateAll().Where(item => item.IsLink);

    /// <summary>
    /// A node looked up by its <c>id</c> field. The index is built once on first use;
    /// if identifiers repeat, the first one encountered wins.
    /// </summary>
    public BookmarkItem? FindById(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        _byId ??= BuildIdIndex();
        return _byId.TryGetValue(id, out var item) ? item : null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _byId = null;
        _totalCount = null;
        _document.Dispose();
    }

    /// <summary>
    /// Builds the model from a parsed document. Three root shapes are supported:
    /// an array of nodes, an object with a <c>roots</c> field (as in Chrome's file), and a single node object.
    /// </summary>
    internal static BookmarksData Create(JsonDocument document)
    {
        var root = document.RootElement;
        var roots = new List<BookmarkItem>();

        switch (root.ValueKind)
        {
            case JsonValueKind.Array:
            {
                var index = 0;
                foreach (var element in root.EnumerateArray())
                {
                    roots.Add(new BookmarkItem(element, parent: null, index, rootJsonPath: $"$[{index}]"));
                    index++;
                }

                break;
            }

            case JsonValueKind.Object
                when root.TryGetProperty("roots", out var rootsElement) &&
                     rootsElement.ValueKind == JsonValueKind.Object:
            {
                var index = 0;
                foreach (var property in rootsElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var hasTitle = BookmarkItem.TryReadString(
                        property.Value,
                        BookmarkItem.TitlePropertyName,
                        out var title);

                    roots.Add(new BookmarkItem(
                        property.Value,
                        parent: null,
                        index,
                        rootJsonPath: $"$.roots.{property.Name}",
                        rootDisplayPath: hasTitle
                            ? null
                            : BookmarkItem.CombineDisplayPath(parentPath: null, property.Name),
                        rootKey: property.Name));
                    index++;
                }

                break;
            }

            case JsonValueKind.Object:
                roots.Add(new BookmarkItem(root, parent: null, indexInParent: 0));
                break;

            default:
                throw new InvalidDataException(
                    "The bookmarks file root must be a JSON array or object, " +
                    $"but {root.ValueKind} was found.");
        }

        return new BookmarksData(document, roots);
    }

    private Dictionary<string, BookmarkItem> BuildIdIndex()
    {
        var map = new Dictionary<string, BookmarkItem>(StringComparer.Ordinal);

        foreach (var item in EnumerateAll())
        {
            if (item.Id is { Length: > 0 } id)
            {
                map.TryAdd(id, item);
            }
        }

        return map;
    }
}
