using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;
using static Monstertacle.Hosting.Tests.WorkerResultHttp;

namespace Monstertacle.Hosting.Tests;

public sealed class ProjectDecisionTests
{
    internal const string Route = "/v1/sessions/decisions/demo/primary/secondary";

    [Fact]
    public async Task FailedDelegatedChildAppearsOnceOnItsOwnersFeed()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var child = await test.Admit(await test.Request());
        var failed = await test.Complete("secondary", "failed", "synthetic diagnostic");
        using var replayWorker = test.Host.Broker.ConnectWorker("secondary");
        await PublishAsync(replayWorker, failed.SessionId, failed, "failed", [Output("synthetic diagnostic")], CancellationToken.None);
        test.SetPolicy(decisionFeed: true);
        using var response = await test.Owner.GetAsync(Route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<JsonElement>();
        var item = Assert.Single(page.GetProperty("events").EnumerateArray());
        Assert.Equal("child_failure_decision_required", item.GetProperty("reason").GetString());
        Assert.Equal(test.Parent.JobId, item.GetProperty("parentJobId").GetGuid());
        Assert.Equal(child.ChildSessionId, item.GetProperty("childSessionId").GetGuid());
        Assert.Equal("failed", item.GetProperty("state").GetString());
        Assert.Equal("confirmed-ended", item.GetProperty("certainty").GetString());
        var cursor = page.GetProperty("nextCursor").GetGuid();
        Assert.Equal(cursor, item.GetProperty("eventId").GetGuid());
        await test.RestartAsync();
        var next = await test.Owner.GetFromJsonAsync<JsonElement>(Route + "?after=" + cursor);
        Assert.Empty(next.GetProperty("events").EnumerateArray());
        Assert.Equal(cursor, next.GetProperty("nextCursor").GetGuid());
    }
}
