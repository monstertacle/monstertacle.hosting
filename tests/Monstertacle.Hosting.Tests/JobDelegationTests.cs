using System.Net;
using System.Net.Http.Json;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;

namespace Monstertacle.Hosting.Tests;

public sealed class JobDelegationTests
{
    [Fact]
    public async Task VerifiedParentExposesItsHandoverThroughHttps()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var state = await test.Owner.GetFromJsonAsync<JobDelegation>(test.Route);
        Assert.Equal(0, state!.Revision);
        Assert.Equal(test.Parent.JobId, state.ParentJobId);
        Assert.Equal(64, state.ParentSha256.Length);
        using var outsider = test.Host.Broker.Connect(test.Host.Issuer.Token("second"));
        using var denied = await outsider.GetAsync(test.Route);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }

    [Fact]
    public async Task OriginalJobsRemainReadableAndDelegableAfterVersionFiveUpgrade()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var old = await test.Owner.GetFromJsonAsync<VerifiedSessionResult>($"{Sessions}/{test.Parent.SessionId}/result");
        await test.RestartAsync(test.Host.State.RestoreVersionFiveLayout);
        var current = await test.Owner.GetFromJsonAsync<VerifiedSessionResult>($"{Sessions}/{test.Parent.SessionId}/result");
        Assert.Equal(old!.Sha256, current!.Sha256);
        Assert.Equal(1, (await test.Admit(await test.Request())).Revision);
    }

    [Fact]
    public async Task InconsistentStoredHandoverBlocksDispositionAndWorkerDispatch()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var request = await test.Request();
        await test.Admit(request);
        using var worker = test.Host.Broker.ConnectWorker("secondary");
        var claim = await Claim(worker, new(Guid.NewGuid()));
        test.Host.State.MismatchStoredHandover(test.Parent.JobId);
        using var read = await test.Owner.GetAsync(test.Route);
        using var retry = await test.Owner.PostAsJsonAsync(test.Route, request);
        using var dispatch = await worker.PostAsync(WorkerJobPath(claim) + "/dispatch", null);
        Assert.Equal(HttpStatusCode.InternalServerError, read.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, retry.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, dispatch.StatusCode);
    }

    [Fact]
    public async Task FailedParentCannotDelegate()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync("failed");
        using var blocked = await test.Owner.GetAsync(test.Route);
        Assert.Equal(HttpStatusCode.NotFound, blocked.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingParentLinkCannotConvertAClaimedChildIntoAnOrdinaryJob(bool keepOrphan)
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var request = await test.Request();
        await test.Admit(request);
        using var worker = test.Host.Broker.ConnectWorker("secondary");
        var claim = await Claim(worker, new(Guid.NewGuid()));
        test.Host.State.LoseDelegationLink(test.Parent.JobId, keepOrphan);
        using var read = await test.Owner.GetAsync(test.Route);
        using var replacement = await test.Owner.PostAsJsonAsync(test.Route, request with { MutationId = Guid.NewGuid() });
        using var dispatch = await worker.PostAsync(WorkerJobPath(claim) + "/dispatch", null);
        Assert.Equal(HttpStatusCode.InternalServerError, read.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, replacement.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, dispatch.StatusCode);
    }

    [Fact]
    public async Task ReconnectAndRacingMutationsAdmitExactlyOneSelectedLane()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var request = await test.Request();
        using var wrong = await test.Owner.PostAsJsonAsync(test.Route, request with { ParentSha256 = new string('0', 64) });
        using var omitted = await test.Owner.PostAsJsonAsync(test.Route,
            new { request.MutationId, request.ParentSha256, request.ChildLane, request.Task });
        using var stale = await test.Owner.PostAsJsonAsync(test.Route, request with { ExpectedRevision = 1 });
        using var unregistered = await test.Owner.PostAsJsonAsync(test.Route, request with { ChildLane = "primary" });
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, omitted.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unregistered.StatusCode);

        var mutations = new[] { request, request with { MutationId = Guid.NewGuid() } };
        var responses = await Task.WhenAll(mutations.Select(candidate => test.Owner.PostAsJsonAsync(test.Route, candidate)));
        var success = Assert.Single(responses, response => response.IsSuccessStatusCode);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        var winner = mutations[Array.IndexOf(responses, success)];
        var child = (await success.Content.ReadFromJsonAsync<JobDelegation>())!;
        foreach (var response in responses) response.Dispose();
        await test.RestartAsync();
        Assert.Equal(child, await test.Admit(winner));
        using var changed = await test.Owner.PostAsJsonAsync(test.Route, winner with { Task = "different instruction" });
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        var view = (await test.Owner.GetFromJsonAsync<SessionStatus>($"{Sessions}/{child.ChildSessionId}"))!;
        Assert.Equal("secondary", Assert.Single(view.Jobs).Lane);
        var sessions = await test.Owner.GetFromJsonAsync<SessionPage>($"{Sessions}?project=demo");
        Assert.Equal(2, sessions!.Sessions.Count);
    }

    [Fact]
    public async Task RevocationPreventsAClaimOrPreviouslyClaimedDispatch()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var request = await test.Request();
        await test.Admit(request);
        using var worker = test.Host.Broker.ConnectWorker("secondary");
        test.SetPolicy(pair: false);
        using var noClaim = await worker.PostAsJsonAsync(WorkerContract.Route + "/claims", new ClaimJob(Guid.NewGuid()));
        using var replay = await test.Owner.PostAsJsonAsync(test.Route, request);
        Assert.Equal(HttpStatusCode.NoContent, noClaim.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, replay.StatusCode);
        test.SetPolicy();
        var granted = await Claim(worker, new(Guid.NewGuid()));
        test.SetPolicy(delegateGrant: false);
        using var denied = await worker.PostAsync(WorkerJobPath(granted) + "/dispatch", null);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }
}
