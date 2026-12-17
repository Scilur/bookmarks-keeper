using System.Globalization;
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
    private const string ExportedFormatName = "bookmarks-reader";
    private const string PayloadPropertyName = "data";

    private readonly JsonDocument _document;
    private readonly JsonElement _payloadRoot;
    private Dictionary<string, BookmarkItem>? _byId;
    private int? _totalCount;
    private bool _disposed;

    private BookmarksData(
        JsonDocument document,
        JsonElement payloadRoot,
        IReadOnlyList<BookmarkItem> roots,
        ImportedMetadata? metadata,
        IReadOnlyList<ImportedDescription> descriptions)
    {
        _document = document;
        _payloadRoot = payloadRoot;
        Roots = roots;
        Metadata = metadata;
        Descriptions = descriptions;
    }

    /// <summary>
    /// Metadata of the file this model was read from, or <see langword="null"/> when the model was
    /// built from a stream that carries no source information.
    /// </summary>
    public BookmarksSource? Source { get; internal set; }

    /// <summary>
    /// The root of the bookmark payload: the file itself for a plain export, or its <c>data</c>
    /// element when the file is a <c>bookmarks-reader</c> envelope with metadata and descriptions.
    /// </summary>
    public JsonElement Root => _payloadRoot;

    /// <summary>Metadata written by the export, or <see langword="null"/> for a plain bookmarks file.</summary>
    public ImportedMetadata? Metadata { get; }

    /// <summary>Descriptions stored in the file; empty for a plain bookmarks file.</summary>
    public IReadOnlyList<ImportedDescription> Descriptions { get; }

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
        var payload = root;
        var pathPrefix = "$";

        // Files written by the export carry metadata and descriptions around the original payload.
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("format", out var format) &&
            format.ValueKind == JsonValueKind.String &&
            string.Equals(format.GetString(), ExportedFormatName, StringComparison.OrdinalIgnoreCase) &&
            root.TryGetProperty(PayloadPropertyName, out var dataElement))
        {
            payload = dataElement;
            pathPrefix = "$." + PayloadPropertyName;
        }

        var roots = BuildRoots(payload, pathPrefix);
        return new BookmarksData(
            document,
            payload,
            roots,
            ReadMetadata(root),
            ReadDescriptions(root));
    }

    private static List<BookmarkItem> BuildRoots(JsonElement payload, string pathPrefix)
    {
        var roots = new List<BookmarkItem>();

        switch (payload.ValueKind)
        {
            case JsonValueKind.Array:
            {
                var index = 0;
                foreach (var element in payload.EnumerateArray())
                {
                    roots.Add(new BookmarkItem(element, parent: null, index, rootJsonPath: $"{pathPrefix}[{index}]"));
                    index++;
                }

                break;
            }

            case JsonValueKind.Object
                when payload.TryGetProperty("roots", out var rootsElement) &&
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
                        rootJsonPath: $"{pathPrefix}.roots.{property.Name}",
                        rootDisplayPath: hasTitle
                            ? null
                            : BookmarkItem.CombineDisplayPath(parentPath: null, property.Name),
                        rootKey: property.Name));
                    index++;
                }

                break;
            }

            case JsonValueKind.Object:
                roots.Add(new BookmarkItem(payload, parent: null, indexInParent: 0));
                break;

            default:
                throw new InvalidDataException(
                    "The bookmarks file root must be a JSON array or object, " +
                    $"but {payload.ValueKind} was found.");
        }

        return roots;
    }

    private static ImportedMetadata? ReadMetadata(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("meta", out var meta) ||
            meta.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? code = meta.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String
            ? codeElement.GetString()
            : null;

        return new ImportedMetadata(
            string.IsNullOrWhiteSpace(code) ? null : code.Trim(),
            meta.GetRawText());
    }

    private static IReadOnlyList<ImportedDescription> ReadDescriptions(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("descriptions", out var map) ||
            map.ValueKind != JsonValueKind.Object)
        {
            return Array.Empty<ImportedDescription>();
        }

        var descriptions = new List<ImportedDescription>();

        foreach (var property in map.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object ||
                string.IsNullOrWhiteSpace(property.Name))
            {
                continue;
            }

            var value = property.Value;
            var status = ReadString(value, "status") ?? "Processed";

            bool? isSuccess = value.TryGetProperty("isSuccess", out var success) &&
                              success.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? success.GetBoolean()
                : null;

            descriptions.Add(new ImportedDescription(
                Url: property.Name,
                Status: status,
                IsSuccess: isSuccess,
                ResultJson: ReadRaw(value, "result"),
                ErrorsJson: ReadRaw(value, "errors"),
                CreatedAt: ReadTimestamp(value, "createdAt"),
                ProcessedAt: ReadTimestamp(value, "processedAt")));
        }

        return descriptions;
    }

    private static string? ReadString(JsonElement value, string property) =>
        value.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static string? ReadRaw(JsonElement value, string property)
    {
        if (!value.TryGetProperty(property, out var element) ||
            element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        // Plain error text is exported as a JSON string; keep the text itself in the database.
        return element.ValueKind == JsonValueKind.String ? element.GetString() : element.GetRawText();
    }

    private static DateTimeOffset? ReadTimestamp(JsonElement value, string property) =>
        ReadString(value, property) is { } text &&
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;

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
