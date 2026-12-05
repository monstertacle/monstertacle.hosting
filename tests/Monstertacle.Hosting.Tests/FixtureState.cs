using Microsoft.Data.Sqlite;

namespace Monstertacle.Hosting.Tests;

internal sealed class FixtureState(string directory)
{
    public string DatabasePath => Path.Combine(directory, "broker.db");
    public string WorkerDirectory => Path.Combine(directory, "worker");

    public void RestoreVersionFiveLayout()
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DROP TRIGGER record_child_failure;
            DROP TABLE decision_events;
            DROP TABLE job_continuations;
            DROP INDEX sessions_by_continuation;
            ALTER TABLE sessions DROP COLUMN continued_from;
            DROP TABLE job_delegations;
            DROP INDEX sessions_by_handover;
            ALTER TABLE sessions DROP COLUMN delegated_from;
            PRAGMA user_version = 5;
            """;
        command.ExecuteNonQuery();
    }

    public void LoseContinuation(Guid parent, bool keepMandate)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = keepMandate ? "UPDATE job_delegations SET continuation_mutation=NULL WHERE parent_job=$job"
            : "DELETE FROM job_continuations WHERE parent_job=$job";
        command.Parameters.AddWithValue("$job", parent.ToString("D"));
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    public bool HasAdmission(Guid mutation)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = DatabasePath, Pooling = false }.ToString());
        connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT EXISTS (SELECT 1 FROM sessions WHERE mutation_id = $mutation);";
        query.Parameters.AddWithValue("$mutation", mutation.ToString("D"));
        return (long)query.ExecuteScalar()! != 0;
    }

    public void MismatchStoredHandover(Guid parent)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = DatabasePath, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE job_delegations SET parent_sha256 = $digest WHERE parent_job = $job;";
        command.Parameters.AddWithValue("$digest", new string('0', 64));
        command.Parameters.AddWithValue("$job", parent.ToString("D"));
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    public void LoseDelegationLink(Guid parent, bool keepOrphan)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = DatabasePath, Pooling = false, ForeignKeys = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = keepOrphan
            ? "UPDATE job_delegations SET parent_job = $missing WHERE parent_job = $parent"
            : "DELETE FROM job_delegations WHERE parent_job = $parent";
        if (keepOrphan) command.Parameters.AddWithValue("$missing", Guid.NewGuid().ToString("D"));
        command.Parameters.AddWithValue("$parent", parent.ToString("D"));
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    public void CorruptArtifact(Guid jobId)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = DatabasePath, Pooling = false }.ToString());
        connection.Open();
        using var change = connection.CreateCommand();
        change.CommandText = "UPDATE job_artifacts SET content = zeroblob(bytes) WHERE job_id = $job;";
        change.Parameters.AddWithValue("$job", jobId.ToString("D"));
        Assert.Equal(1, change.ExecuteNonQuery());
    }
}
