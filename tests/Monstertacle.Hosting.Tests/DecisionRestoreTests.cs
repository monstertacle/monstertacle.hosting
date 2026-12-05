using Microsoft.Data.Sqlite;

namespace Monstertacle.Hosting.Tests;

public sealed class DecisionRestoreTests
{
    [Theory]
    [InlineData("DROP TRIGGER record_child_failure")]
    [InlineData("DROP TABLE decision_events")]
    public async Task BrokerRefusesPartialVersionEightRestoreBeforeServing(string missingPart)
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => test.RestartAsync(() =>
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = test.Host.State.DatabasePath, Pooling = false }.ToString());
            db.Open();
            using var partial = db.CreateCommand();
            partial.CommandText = missingPart;
            partial.ExecuteNonQuery();
        }));
        Assert.Contains("decision feed", error.Message);
    }
}
