namespace BookmarksReader.DAL.Storage;

/// <summary>Import code lookups used to pick a free code.</summary>
public sealed partial class SqliteBookmarkStore
{
    /// <summary>All import codes currently stored, regardless of their state.</summary>
    public IReadOnlyList<string> GetImportCodes()
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT code FROM documents WHERE code IS NOT NULL;";

        var codes = new List<string>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            codes.Add(reader.GetString(0));
        }

        return codes;
    }
}
