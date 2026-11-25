using System.Security.Cryptography;
using System.Text.Json;

namespace BookmarksReader.DAL.Bookmarks;

/// <summary>
/// Reads a bookmarks JSON file (an array of nodes in a Chrome-like format) and returns
/// a navigable object model.
/// </summary>
/// <remarks>
/// The file is parsed in a single pass through <see cref="JsonDocument"/>: the text is neither
/// copied into a string nor deserialized into intermediate DTOs, so reading stays linear in time
/// and predictable in memory even for files of hundreds of megabytes. Model nodes are created
/// on demand — see <see cref="BookmarkItem.Children"/>.
/// </remarks>
public sealed class BookmarksDataReader
{
    private const int BufferSize = 64 * 1024;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 1024,
    };

    /// <summary>Reads the file at the specified path and attaches its source metadata.</summary>
    /// <exception cref="ArgumentException">The path is empty or contains invalid characters.</exception>
    /// <exception cref="FileNotFoundException">The file was not found.</exception>
    /// <exception cref="InvalidDataException">The content is not valid JSON of the expected shape.</exception>
    public BookmarksData Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var fullPath = Path.GetFullPath(path);
        using var stream = OpenRead(fullPath, useAsync: false);

        var data = ReadCore(stream, fullPath);
        data.Source = CreateSource(fullPath, stream);
        return data;
    }

    /// <summary>Reads data from a stream; the stream is left open.</summary>
    /// <exception cref="InvalidDataException">The content is not valid JSON of the expected shape.</exception>
    public BookmarksData Read(Stream stream) => ReadCore(stream, path: null);

    /// <summary>Asynchronously reads the file at the specified path and attaches its source metadata.</summary>
    public async Task<BookmarksData> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var fullPath = Path.GetFullPath(path);
        await using var stream = OpenRead(fullPath, useAsync: true);

        var data = await ReadCoreAsync(stream, fullPath, cancellationToken).ConfigureAwait(false);
        data.Source = await CreateSourceAsync(fullPath, stream, cancellationToken).ConfigureAwait(false);
        return data;
    }

    /// <summary>Asynchronously reads data from a stream; the stream is left open.</summary>
    public Task<BookmarksData> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
        => ReadCoreAsync(stream, path: null, cancellationToken);

    private static FileStream OpenRead(string path, bool useAsync) => new(path, new FileStreamOptions
    {
        Mode = FileMode.Open,
        Access = FileAccess.Read,
        Share = FileShare.Read,
        BufferSize = BufferSize,
        Options = FileOptions.SequentialScan | (useAsync ? FileOptions.Asynchronous : FileOptions.None),
    });

    private static BookmarksSource CreateSource(string fullPath, FileStream stream)
    {
        stream.Position = 0;
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        return new BookmarksSource(fullPath, Path.GetFileName(fullPath), stream.Length, hash);
    }

    private static async Task<BookmarksSource> CreateSourceAsync(string fullPath, FileStream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        return new BookmarksSource(fullPath, Path.GetFileName(fullPath), stream.Length, hash);
    }

    private static BookmarksData ReadCore(Stream stream, string? path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        SkipUtf8Bom(stream);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(stream, DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(DescribeFailure(path), ex);
        }

        return BuildModel(document);
    }

    private static async Task<BookmarksData> ReadCoreAsync(Stream stream, string? path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        await SkipUtf8BomAsync(stream, cancellationToken).ConfigureAwait(false);

        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(stream, DocumentOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(DescribeFailure(path), ex);
        }

        return BuildModel(document);
    }

    private static BookmarksData BuildModel(JsonDocument document)
    {
        try
        {
            return BookmarksData.Create(document);
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>Skips the UTF-8 BOM: some exporters write the file with one.</summary>
    private static void SkipUtf8Bom(Stream stream)
    {
        if (!stream.CanSeek || stream.Position != 0)
        {
            return;
        }

        Span<byte> bom = stackalloc byte[3];
        var read = stream.Read(bom);
        if (read < 3 || bom[0] != 0xEF || bom[1] != 0xBB || bom[2] != 0xBF)
        {
            stream.Position = 0;
        }
    }

    private static async ValueTask SkipUtf8BomAsync(Stream stream, CancellationToken cancellationToken)
    {
        if (!stream.CanSeek || stream.Position != 0 || stream.Length < 3)
        {
            return;
        }

        var bom = new byte[3];
        var read = await stream.ReadAsync(bom.AsMemory(0, 3), cancellationToken).ConfigureAwait(false);
        if (read < 3 || bom[0] != 0xEF || bom[1] != 0xBB || bom[2] != 0xBF)
        {
            stream.Position = 0;
        }
    }

    private static string DescribeFailure(string? path) => path is null
        ? "Failed to parse JSON: the content is corrupted or does not match the bookmarks format."
        : $"Failed to parse the bookmarks file \"{path}\": the content is corrupted or does not match the bookmarks format.";
}
