using System.Net.Http.Json;
using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.WorkerHost;
using Monstertacle.Multisession;
using Monstertacle.Multisession.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;

namespace Monstertacle.Hosting.Tests;

public sealed class ParentWorkerTests
{
    [Theory]
    [InlineData("retained")]
    [InlineData("missing")]
    [InlineData("advanced")]
    [InlineData("closed")]
    [InlineData("different-parent-output")]
    public async Task RestartedWorkerRunsOnceOnlyInTheRetainedParentSession(string history)
    {
        await using var test = new DelegationFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var reference = DeterministicProvider.Bind("fixture");
        var state = test.Host.State.WorkerDirectory;
        var scope = Guid.NewGuid();
        Task<SessionRuntime> Open() => WorkerRuntime.OpenAsync(state, scope, [reference.Registration], [reference.Profile], token);
        if (history is "retained" or "advanced" or "closed")
        {
            await using var first = await Open();
            await test.StartAsync(originalWorker: () => RunOne(test, first, token));
            if (history == "advanced")
                await InsertRetained(first, test.Parent.JobId, Guid.NewGuid(), "another authorized turn", token);
            if (history == "closed") await first.Sessions.CloseSessionAsync(test.Parent.JobId, token);
        }
        else
        {
            await test.StartAsync();
            if (history == "different-parent-output")
            {
                await using var changed = await Open();
                await changed.Sessions.CreateSessionAsync(test.Parent.JobId, "fixture", new(null, null), token);
                await InsertRetained(changed, test.Parent.JobId, test.Parent.Fence, "different original result", token);
            }
        }

        var mandate = await ParentContinuationTests.Prepare(test);
        var accepted = await ParentContinuationTests.EnableAndAccept(test, mandate);
        await test.RestartAsync();
        await using var runtime = await Open();
        var claim = await RunOne(test, runtime, token);
        Assert.Equal(accepted.ContinuationSessionId, claim.SessionId);
        Assert.Equal(test.Parent.JobId, claim.Parent!.JobId);
        Assert.Equal(test.Parent.Fence, claim.Parent.Fence);
        Assert.Null(await runtime.Sessions.GetSessionAsync(claim.JobId, token));
        var followup = await runtime.Requests.GetRequestAsync(claim.Fence, token);
        var result = (await test.Owner.GetFromJsonAsync<VerifiedSessionResult>($"{Sessions}/{claim.SessionId}/result", token))!;
        var evidence = Assert.Single(result.Manifest.Jobs).Result!.Manifest.Evidence;
        if (history == "retained")
        {
            Assert.Equal("succeeded", evidence.State);
            Assert.Equal(test.Parent.JobId, followup!.SessionId);
            Assert.Equal(RequestState.Succeeded, followup.State);
            Assert.Equal($"fixture: Acknowledge the accepted child result {mandate.ChildSessionId:D} with SHA-256 {mandate.ChildSha256}.", followup.Result!.Output);
            var requests = await runtime.Requests.ListRequestsAsync(test.Parent.JobId, 5, null, token);
            Assert.Equal(new HashSet<Guid> { test.Parent.Fence, claim.Fence }, requests.Items.Select(r => r.RequestId).ToHashSet());
        }
        else
        {
            Assert.Equal(new("failed", "not-started"), evidence);
            Assert.Null(followup);
            if (history == "missing") Assert.Null(await runtime.Sessions.GetSessionAsync(test.Parent.JobId, token));
        }
        using var client = test.Host.Broker.ConnectWorker("primary");
        Assert.Null(await new WorkerBrokerClient(client).ClaimAsync(Guid.NewGuid(), token));
    }

    [Fact]
    public async Task ReconciliationRefusesAnotherSubmissionAtTheContinuationFence()
    {
        await using var test = new DelegationFixture();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        var provider = DeterministicProvider.Bind("fixture");
        var state = test.Host.State.WorkerDirectory;
        await using var runtime = await WorkerRuntime.OpenAsync(state, Guid.NewGuid(), [provider.Registration], [provider.Profile], token);
        await test.StartAsync(originalWorker: () => RunOne(test, runtime, token));
        var mandate = await ParentContinuationTests.Prepare(test);
        await ParentContinuationTests.EnableAndAccept(test, mandate);
        using var http = test.Host.Broker.ConnectWorker("primary");
        var broker = new WorkerBrokerClient(http);
        var ledger = new WorkerLedger(state);
        var (mutation, _) = ledger.Read();
        var claim = (await broker.ClaimAsync(mutation, token))!;
        ledger.Attach(mutation, claim);
        Assert.NotNull(await broker.AuthorizeAsync(claim, token));
        await InsertRetained(runtime, test.Parent.JobId, claim.Fence, "different stored submission", token);
        var worker = new WorkerDispatch(ledger, broker, runtime, "fixture", false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => worker.PollAsync(token));
        Assert.Equal("dispatch-authorized", (await broker.StatusAsync(claim, token)).State);
        Assert.Equal(claim, ledger.Read().Claim);
    }

    private static async Task InsertRetained(SessionRuntime runtime, Guid session, Guid request, string input, CancellationToken token)
    {
        await runtime.Requests.SubmitAsync(request, new(session, input, TimeSpan.FromMinutes(2), null, false), token);
        while ((await runtime.Requests.GetRequestAsync(request, token))?.State != RequestState.Succeeded)
            await Task.Delay(20, token);
    }

    private static async Task<JobClaim> RunOne(DelegationFixture test, SessionRuntime runtime, CancellationToken token)
    {
        using var client = test.Host.Broker.ConnectWorker("primary");
        var ledger = new WorkerLedger(test.Host.State.WorkerDirectory);
        var worker = new WorkerDispatch(ledger, new WorkerBrokerClient(client), runtime, "fixture", false);
        var broker = new WorkerBrokerClient(client);
        var (mutation, _) = ledger.Read();
        var claim = (await broker.ClaimAsync(mutation, token))!;
        ledger.Attach(mutation, claim);
        while (ledger.Read().Claim is not null)
        {
            await worker.PollAsync(token);
            await Task.Delay(20, token);
        }
        return claim;
    }
}
