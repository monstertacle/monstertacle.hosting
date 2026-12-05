using System.Net;
using System.Net.Http.Json;
using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.WorkerHost;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;

namespace Monstertacle.Hosting.Tests;

public sealed class ParentContinuationTests
{
    internal static async Task<RegisterParentContinuation> Prepare(DelegationFixture test)
    {
        var request = await test.Request();
        var pending = await test.Admit(request);
        await test.Complete("secondary", "succeeded", "child evidence");
        var child = pending.ChildSessionId!.Value;
        var evidence = (await test.Owner.GetFromJsonAsync<VerifiedSessionResult>($"{Sessions}/{child}/result"))!;
        return new(Guid.NewGuid(), 1, request.ParentSha256, child, evidence.Sha256);
    }

    [Fact]
    public async Task OwnerRegistersOneParentAcknowledgementBeforeAcceptingChild()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var mandate = await Prepare(test);
        test.SetPolicy(continueParent: true);
        await using var edge = await test.Host.Mcp.StartAsync();
        var endpoint = new Uri(new Uri(edge.Urls.Single()), "/mcp");
        using var http = test.Host.Mcp.Connect(endpoint, "first");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var mcp = await McpTestClient.ConnectMcp(endpoint, http, deadline.Token);
        var args = new Dictionary<string, object?> { ["sessionId"] = test.Parent.SessionId, ["jobId"] = test.Parent.JobId, ["request"] = mandate };
        var planned = McpTestClient.ReadMcp<JobDelegation>(await mcp.CallToolAsync("job_register_parent_continuation", args, cancellationToken: deadline.Token));
        Assert.Equal(mandate.MutationId, planned.ContinuationMutationId);
        var acceptance = Acceptance(mandate);
        async Task<JobDelegation> Accept()
        {
            using var response = await test.Owner.PostAsJsonAsync(test.Route + "/accept", acceptance);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JobDelegation>())!;
        }
        var receipts = await Task.WhenAll(Accept(), Accept());
        Assert.Equal(receipts[0], receipts[1]);
        Assert.NotNull(receipts[0].ContinuationSessionId);
        await test.RestartAsync();
        Assert.Equal(receipts[0], await Accept());
        var status = await test.Owner.GetFromJsonAsync<SessionStatus>($"{Sessions}/{receipts[0].ContinuationSessionId}");
        Assert.Equal("primary", Assert.Single(status!.Jobs).Lane);
        using var late = await test.Owner.PostAsJsonAsync(test.Route + "/continuation", mandate with { MutationId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
    }

    [Fact]
    public async Task RegistrationAndAcceptanceHaveSeparateCurrentGrantsAndRequireExactEvidence()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var mandate = await Prepare(test);
        var path = test.Route + "/continuation";
        using var denied = await test.Owner.PostAsJsonAsync(path, mandate);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        test.SetPolicy(continueParent: true, projectName: "another");
        using var otherProject = await test.Owner.PostAsJsonAsync(path, mandate);
        Assert.Equal(HttpStatusCode.NotFound, otherProject.StatusCode);
        test.SetPolicy(accept: false, continueParent: true);
        using var otherOwner = test.Host.Broker.Connect(test.Host.Issuer.Token("second"));
        using var foreign = await otherOwner.PostAsJsonAsync(path, mandate);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        foreach (var stale in new[] { mandate with { ExpectedRevision = 0 }, mandate with { ChildSessionId = Guid.NewGuid() },
            mandate with { ChildSha256 = new string('a',64) }, mandate with { ParentSha256 = new string('a',64) } })
        {
            using var rejected = await test.Owner.PostAsJsonAsync(path, stale);
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        }
        using var registered = await test.Owner.PostAsJsonAsync(path, mandate);
        registered.EnsureSuccessStatusCode();
        var acceptance = Acceptance(mandate);
        using var cannotAccept = await test.Owner.PostAsJsonAsync(test.Route + "/accept", acceptance);
        Assert.Equal(HttpStatusCode.NotFound, cannotAccept.StatusCode);
        test.SetPolicy();
        using var revoked = await test.Owner.PostAsJsonAsync(test.Route + "/accept", acceptance);
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        var pending = await test.Owner.GetFromJsonAsync<JobDelegation>(test.Route);
        Assert.Equal(1, pending!.Revision);
        Assert.Null(pending.ContinuationSessionId);
    }

    [Fact]
    public async Task LegacyWorkerCannotClaimAndRevokingAfterClaimPreventsDispatch()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var mandate = await Prepare(test);
        await EnableAndAccept(test, mandate);
        test.Host.Certificates.RegisterWorker("other-registration", "primary");
        await test.RestartAsync();
        using var alternate = test.Host.Broker.ConnectWorker("other-registration");
        Assert.Null(await new WorkerBrokerClient(alternate).ClaimAsync(Guid.NewGuid(), default));
        using var worker = test.Host.Broker.ConnectWorker("primary");
        using var missed = await worker.PostAsJsonAsync(WorkerContract.Route + "/claims", new ClaimJob(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NoContent, missed.StatusCode);
        var capable = new WorkerBrokerClient(worker);
        var claim = (await capable.ClaimAsync(Guid.NewGuid(), default))!;
        Assert.Equal(test.Parent.JobId, claim.Parent!.JobId);
        Assert.Equal(test.Parent.Fence, claim.Parent.Fence);
        Assert.Equal(mandate.ChildSha256, claim.Parent.ChildSha256);
        using var legacy = await worker.PostAsync(WorkerJobPath(claim) + "/dispatch", null);
        Assert.Equal(HttpStatusCode.Forbidden, legacy.StatusCode);
        test.SetPolicy();
        Assert.Null(await capable.AuthorizeAsync(claim, default));
        Assert.Equal("claimed", (await capable.StatusAsync(claim, default)).State);
        test.SetPolicy(continueParent: true);
        var dispatch = await capable.AuthorizeAsync(claim, default);
        Assert.Equal($"Acknowledge the accepted child result {mandate.ChildSessionId:D} with SHA-256 {mandate.ChildSha256}.", dispatch!.Task);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnInconsistentRestoreCannotAcceptAPreviouslyRegisteredMandateAsOrdinary(bool keepMandate)
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var mandate = await Prepare(test);
        test.SetPolicy(continueParent: true);
        using var registered = await test.Owner.PostAsJsonAsync(test.Route + "/continuation", mandate);
        registered.EnsureSuccessStatusCode();
        await test.RestartAsync(() => test.Host.State.LoseContinuation(test.Parent.JobId, keepMandate));
        using var read = await test.Owner.GetAsync(test.Route);
        using var accept = await test.Owner.PostAsJsonAsync(test.Route + "/accept", Acceptance(mandate));
        Assert.Equal(HttpStatusCode.InternalServerError, read.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, accept.StatusCode);
        using var worker = test.Host.Broker.ConnectWorker("primary");
        Assert.Null(await new WorkerBrokerClient(worker).ClaimAsync(Guid.NewGuid(), default));
    }

    internal static AcceptDelegatedJob Acceptance(RegisterParentContinuation mandate) =>
        new(Guid.NewGuid(), 1, mandate.ChildSessionId, mandate.ChildSha256);

    internal static async Task<JobDelegation> EnableAndAccept(DelegationFixture test, RegisterParentContinuation mandate)
    {
        test.SetPolicy(continueParent: true);
        using var registered = await test.Owner.PostAsJsonAsync(test.Route + "/continuation", mandate);
        registered.EnsureSuccessStatusCode();
        using var accepted = await test.Owner.PostAsJsonAsync(test.Route + "/accept", Acceptance(mandate));
        accepted.EnsureSuccessStatusCode();
        return (await accepted.Content.ReadFromJsonAsync<JobDelegation>())!;
    }
}
