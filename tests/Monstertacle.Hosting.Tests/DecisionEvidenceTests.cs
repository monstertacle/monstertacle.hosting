using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;
using static Monstertacle.Hosting.Tests.ProjectDecisionTests;
using static Monstertacle.Hosting.Tests.WorkerResultHttp;

namespace Monstertacle.Hosting.Tests;

public sealed class DecisionEvidenceTests
{
    [Theory]
    [InlineData("interrupted")]
    [InlineData("timed-out")]
    public async Task UnknownWorkerEvidenceRequiresAnActualConfirmedRefinement(string state)
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        await test.Admit(await test.Request());
        test.SetPolicy(decisionFeed: true);
        using var worker = test.Host.Broker.ConnectWorker("secondary");
        var child = await Claim(worker, new(Guid.NewGuid()));
        using var dispatch = await worker.PostAsync(WorkerJobPath(child) + "/dispatch", null);
        dispatch.EnsureSuccessStatusCode();
        var route = WorkerJobPath(child) + "/observation";
        using var otherWorker = test.Host.Broker.ConnectWorker("primary");
        using var wrong = await otherWorker.PostAsJsonAsync(route, new JobObservation(state, "confirmed-ended"));
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
        using var observed = await worker.PostAsJsonAsync(route, new JobObservation(state, "unknown"));
        observed.EnsureSuccessStatusCode();
        Assert.Empty((await test.Owner.GetFromJsonAsync<DecisionPage>(Route))!.Events);
        using var refined = await worker.PostAsJsonAsync(route, new JobObservation(state, "confirmed-ended"));
        refined.EnsureSuccessStatusCode();
        var item = Assert.Single((await test.Owner.GetFromJsonAsync<DecisionPage>(Route))!.Events);
        Assert.Equal((child.JobId, state, "confirmed-ended"), (item.ChildJobId, item.State, item.Certainty));
    }

    [Fact]
    public async Task SuccessfulChildAndAnOrdinaryFailedJobNeverRequireTheDelegationDecision()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        await test.Admit(await test.Request());
        await test.Complete("secondary", "succeeded", "successful child");
        var start = new StartSession(Guid.NewGuid(), "demo", "ordinary");
        using var created = await test.Owner.PostAsJsonAsync(BrokerTestIdentity.Sessions, start);
        created.EnsureSuccessStatusCode();
        await test.Complete("primary", "failed", "ordinary failure");
        test.SetPolicy(decisionFeed: true);
        Assert.Empty((await test.Owner.GetFromJsonAsync<DecisionPage>(Route))!.Events);
    }

    [Fact]
    public async Task UpgradingATerminalChildAndReplayingItsReceiptProducesNoHistoricalEvent()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        await test.Admit(await test.Request());
        var failed = await test.Complete("secondary", "failed", "old receipt");
        await test.RestartAsync(() =>
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = test.Host.State.DatabasePath, Pooling = false }.ToString());
            connection.Open();
            using var oldVersion = connection.CreateCommand();
            oldVersion.CommandText = "DROP TRIGGER record_child_failure; DROP TABLE decision_events; PRAGMA user_version=7;";
            oldVersion.ExecuteNonQuery();
        });
        using var worker = test.Host.Broker.ConnectWorker("secondary");
        await PublishAsync(worker, failed.SessionId, failed, "failed", [Output("old receipt")], CancellationToken.None);
        test.SetPolicy(decisionFeed: true);
        Assert.Empty((await test.Owner.GetFromJsonAsync<DecisionPage>(Route))!.Events);
    }
}
