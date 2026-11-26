using System.Globalization;
using Microsoft.Data.Sqlite;

namespace BookmarksReader.DAL.Storage;

/// <summary>Persistence for background job runs.</summary>
public sealed partial class SqliteBookmarkStore
{
    /// <summary>Creates a run row for a background job and returns its identifier.</summary>
    public long CreateJobRun(string jobType, string? mode, long? documentId, string? documentCode, DateTimeOffset startedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobType);
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO job_runs (job_type, mode, document_id, document_code, status, started_at)
            VALUES ($type, $mode, $document, $code, 'Running', $started);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$type", jobType);
        command.Parameters.AddWithValue("$mode", (object?)mode ?? DBNull.Value);
        command.Parameters.AddWithValue("$document", (object?)documentId ?? DBNull.Value);
        command.Parameters.AddWithValue("$code", (object?)documentCode ?? DBNull.Value);
        command.Parameters.AddWithValue("$started", FormatTimestamp(startedAt));

        return (long)command.ExecuteScalar()!;
    }

    /// <summary>Finishes a job run with the collected counters.</summary>
    public bool FinishJobRun(
        long runId,
        string status,
        DateTimeOffset finishedAt,
        int processed,
        int failed,
        int unsupported,
        int created,
        int reused,
        string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(status);
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE job_runs
            SET status = $status,
                finished_at = $finished,
                processed_count = $processed,
                failed_count = $failed,
                unsupported_count = $unsupported,
                created_count = $created,
                reused_count = $reused,
                error = $error
            WHERE id = $id AND status = 'Running';
            """;
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$finished", FormatTimestamp(finishedAt));
        command.Parameters.AddWithValue("$processed", processed);
        command.Parameters.AddWithValue("$failed", failed);
        command.Parameters.AddWithValue("$unsupported", unsupported);
        command.Parameters.AddWithValue("$created", created);
        command.Parameters.AddWithValue("$reused", reused);
        command.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", runId);

        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Recent job runs, newest first.</summary>
    public IReadOnlyList<JobRunRecord> GetJobRuns(int take)
    {
        Initialize();

        take = Math.Clamp(take, 1, 500);

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, job_type, mode, document_id, document_code, status, started_at, finished_at,
                   processed_count, failed_count, unsupported_count, created_count, reused_count, error
            FROM job_runs
            ORDER BY id DESC
            LIMIT $take;
            """;
        command.Parameters.AddWithValue("$take", take);

        var runs = new List<JobRunRecord>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            runs.Add(new JobRunRecord(
                Id: reader.GetInt64(0),
                JobType: reader.GetString(1),
                Mode: reader.IsDBNull(2) ? null : reader.GetString(2),
                DocumentId: reader.IsDBNull(3) ? null : reader.GetInt64(3),
                DocumentCode: reader.IsDBNull(4) ? null : reader.GetString(4),
                Status: reader.GetString(5),
                StartedAt: ParseJobTimestamp(reader.GetString(6))!.Value,
                FinishedAt: ParseJobTimestamp(reader.IsDBNull(7) ? null : reader.GetString(7)),
                ProcessedCount: reader.GetInt32(8),
                FailedCount: reader.GetInt32(9),
                UnsupportedCount: reader.GetInt32(10),
                CreatedCount: reader.GetInt32(11),
                ReusedCount: reader.GetInt32(12),
                Error: reader.IsDBNull(13) ? null : reader.GetString(13)));
        }

        return runs;
    }

    /// <summary>Deletes one finished run; a run that is still <c>Running</c> is kept.</summary>
    public bool DeleteJobRun(long runId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM job_runs WHERE id = $id AND status <> 'Running';";
        command.Parameters.AddWithValue("$id", runId);

        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Deletes every finished run and returns the number of removed rows.</summary>
    public int ClearJobRuns()
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM job_runs WHERE status <> 'Running';";

        return command.ExecuteNonQuery();
    }

    /// <summary>Marks runs left in <c>Running</c> by a previous process as <c>Interrupted</c>.</summary>
    public int MarkRunningJobRunsInterrupted(DateTimeOffset finishedAt)
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE job_runs
            SET status = 'Interrupted', finished_at = $finished
            WHERE status = 'Running';
            """;
        command.Parameters.AddWithValue("$finished", FormatTimestamp(finishedAt));

        return command.ExecuteNonQuery();
    }

    private static DateTimeOffset? ParseJobTimestamp(string? value) =>
        value is null
            ? null
            : DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
