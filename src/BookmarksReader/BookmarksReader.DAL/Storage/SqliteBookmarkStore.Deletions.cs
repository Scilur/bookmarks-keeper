using Microsoft.Data.Sqlite;

namespace BookmarksReader.DAL.Storage;

/// <summary>Deletion of single nodes with cleanup of descriptions that nobody references anymore.</summary>
public sealed partial class SqliteBookmarkStore
{
    /// <summary>Deletes one bookmark; descriptions left without references are removed.</summary>
    public bool DeleteBookmark(long bookmarkId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM bookmarks WHERE id = $id;";
        command.Parameters.AddWithValue("$id", bookmarkId);
        var deleted = command.ExecuteNonQuery() > 0;

        if (deleted)
        {
            DeleteOrphanDescriptions(connection, transaction);
        }

        transaction.Commit();
        return deleted;
    }

    /// <summary>Deletes a folder with its subtree; descriptions left without references are removed.</summary>
    public bool DeleteFolder(long folderId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM folders WHERE id = $id;";
        command.Parameters.AddWithValue("$id", folderId);
        var deleted = command.ExecuteNonQuery() > 0;

        if (deleted)
        {
            DeleteOrphanDescriptions(connection, transaction);
        }

        transaction.Commit();
        return deleted;
    }

    /// <summary>
    /// Removes processed descriptions that no bookmark points to. Rows being processed right now
    /// are kept so a running collection is not interrupted.
    /// </summary>
    private static int DeleteOrphanDescriptions(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM descriptions
            WHERE status <> $inProcess
              AND NOT EXISTS (
                  SELECT 1 FROM bookmarks b
                  WHERE b.description_id = descriptions.id
                     OR b.description_id = descriptions.parent_description_id);
            """;
        command.Parameters.AddWithValue("$inProcess", DescriptionStatus.InProcess);
        return command.ExecuteNonQuery();
    }
}
