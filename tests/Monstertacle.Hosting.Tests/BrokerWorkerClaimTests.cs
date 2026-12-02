using System.Net;
using System.Net.Http.Json;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;

namespace Monstertacle.Hosting.Tests;

public sealed class BrokerWorkerClaimTests
{
    [Fact]
    public async Task WorkerClaimsAreLaneBoundAndCancellationFencesDispatchAcrossRestart()
    {
        await using var fixture = new BrokerFixture();
        fixture.Certificates.RegisterWorker("primary");
        fixture.Certificates.RegisterWorker("secondary");
        fixture.Certificates.RegisterWorker("third");
        fixture.Policy.SetPeople("first");
        using var caller = await fixture.Broker.StartAsync("first");
        using var primary = fixture.Broker.ConnectWorker("primary");
        using var secondary = fixture.Broker.ConnectWorker("secondary");
        using var third = fixture.Broker.ConnectWorker("third");
        var request = new StartSession(Guid.NewGuid(), "demo", "fixture");
        using var accepted = await caller.PostAsJsonAsync(Sessions, request);
        var session = await ReadStatus(accepted);
        var claimMutation = new ClaimJob(Guid.NewGuid());
        const string claims = WorkerContract.Route + "/claims";

        using var edgeClaim = await caller.PostAsJsonAsync(claims, claimMutation);
        using var workerRead = await primary.GetAsync($"{Sessions}/{session.SessionId}");
        using var unrelatedLane = await third.PostAsJsonAsync(claims, claimMutation);
        Assert.Equal(HttpStatusCode.Forbidden, edgeClaim.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, workerRead.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, unrelatedLane.StatusCode);

        var parallel = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Claim(primary, claimMutation)));
        var first = parallel[0];
        Assert.All(parallel, claim => Assert.Equal(first, claim));
        Assert.Equal(session.Jobs.Single(job => job.Lane == "primary").JobId, first.JobId);
        var second = await Claim(secondary, claimMutation);
        Assert.Equal(session.Jobs.Single(job => job.Lane == "secondary").JobId, second.JobId);
        var firstPath = WorkerJobPath(first);
        var secondPath = WorkerJobPath(second);
        using var crossLane = await secondary.PostAsync($"{firstPath}/dispatch", null);
        Assert.Equal(HttpStatusCode.NotFound, crossLane.StatusCode);
        await fixture.Broker.StopAsync();

        using var reconnected = await fixture.Broker.StartAsync("first");
        using var primaryRestart = fixture.Broker.ConnectWorker("primary");
        using var secondaryRestart = fixture.Broker.ConnectWorker("secondary");
        Assert.Equal(first, await Claim(primaryRestart, claimMutation));
        using var dispatch = await primaryRestart.PostAsync($"{firstPath}/dispatch", null);
        var grant = await dispatch.Content.ReadFromJsonAsync<JobDispatch>();
        Assert.Equal(HttpStatusCode.OK, dispatch.StatusCode);
        Assert.Equal(first.Fence, grant?.Claim.Fence);
        Assert.Equal(request.Task, grant?.Task);
        using var repeatDispatch = await primaryRestart.PostAsync($"{firstPath}/dispatch", null);
        Assert.Equal(grant, await repeatDispatch.Content.ReadFromJsonAsync<JobDispatch>());

        fixture.Policy.SetPeople("second");
        using var revokedDispatch = await secondaryRestart.PostAsync($"{secondPath}/dispatch", null);
        using var revokedReplay = await primaryRestart.PostAsync($"{firstPath}/dispatch", null);
        Assert.Equal(HttpStatusCode.Forbidden, revokedDispatch.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, revokedReplay.StatusCode);
        fixture.Policy.SetPeople("first");

        var cancel = new CancelSession(Guid.NewGuid());
        var cancelPath = $"{Sessions}/{session.SessionId}/cancel";
        using var cancelled = await reconnected.PostAsJsonAsync(cancelPath, cancel);
        using var cancelReplay = await reconnected.PostAsJsonAsync(cancelPath, cancel);
        var result = await ReadStatus(cancelled);
        Assert.Equal(result.Jobs.ToArray(), (await ReadStatus(cancelReplay)).Jobs.ToArray());
        Assert.Equal("dispatch-authorized", result.Jobs.Single(job => job.Lane == "primary").State);
        Assert.Equal("cancelled", result.Jobs.Single(job => job.Lane == "secondary").State);
        Assert.All(result.Jobs, job => Assert.True(job.CancellationRequested));
        using var cannotDispatch = await secondaryRestart.PostAsync($"{secondPath}/dispatch", null);
        Assert.Equal(HttpStatusCode.Conflict, cannotDispatch.StatusCode);
        var observed = await primaryRestart.GetFromJsonAsync<JobClaim>(firstPath);
        Assert.True(observed!.CancellationRequested);
        var running = new JobObservation("running", "in-progress", true);
        using var reportedRunning = await primaryRestart.PostAsJsonAsync($"{firstPath}/observation", running);
        Assert.Equal(HttpStatusCode.NoContent, reportedRunning.StatusCode);
        var unresolved = new JobObservation("interrupted", "unknown", true);
        using var reportedUncertainty = await primaryRestart.PostAsJsonAsync($"{firstPath}/observation", unresolved);
        Assert.Equal(HttpStatusCode.NoContent, reportedUncertainty.StatusCode);
        using var invalidRegression = await primaryRestart.PostAsJsonAsync($"{firstPath}/observation", running);
        Assert.Equal(HttpStatusCode.Conflict, invalidRegression.StatusCode);
        var unresolvedStatus = await reconnected.GetFromJsonAsync<SessionStatus>($"{Sessions}/{session.SessionId}");
        var active = unresolvedStatus!.Jobs.Single(job => job.JobId == first.JobId);
        Assert.True(active.CancellationUnsupported);
        Assert.Equal("unknown", active.ExecutionCertainty);
        await fixture.Broker.StopAsync();
    }

}
