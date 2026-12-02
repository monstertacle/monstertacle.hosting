using System.Net.Http.Json;
using Microsoft.Agents.AI;
using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.WorkerHost;
using Monstertacle.Multisession.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;

namespace Monstertacle.Hosting.Tests;

public sealed class BrokerWorkerRecoveryTests
{
    [Fact]
    public async Task TwoWorkersCompleteAndRecoverLostResponsesWithoutDuplicateExecution()
    {
        await using var fixture = new BrokerFixture();
        fixture.Policy.SetPeople("first");
        fixture.Certificates.RegisterWorker("primary");
        fixture.Certificates.RegisterWorker("secondary");
        using var caller = await fixture.Broker.StartAsync("first");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        using var start = await caller.PostAsJsonAsync(Sessions, new StartSession(Guid.NewGuid(), "demo", "fixture"), ct);
        var admitted = await ReadStatus(start);
        var primary = admitted.Jobs.Single(job => job.Lane == "primary");
        var directory = fixture.State.WorkerDirectory;
        var trust = Guid.NewGuid();
        using var chat = new FixtureChatClient();
        var agent = new ChatClientAgent(chat, new ChatClientAgentOptions { Id = "fixture-agent", Name = "fixture" });
        var registration = WorkerRegistration.AgentFramework("fixture", "fixture-provider", "fixture-model", "1",
            new() { AdapterId = "fixture-adapter" }, _ => agent);
        var binding = WorkerApplication.SelectRegistration("fixture", [registration]);
        Assert.Same(registration, binding);
        Assert.Throws<InvalidOperationException>(() => WorkerApplication.SelectRegistration("unregistered", [registration]));
        Guid fence;
        using (var reconnect = fixture.Broker.ConnectWorker("primary",
            handler => new LoseResponse(new LoseResponse(handler, "/dispatch"), "/claims")))
        await using (var runtime = await WorkerRuntime.OpenAsync(directory, trust, [binding.Provider], [binding.Profile], ct))
        {
            var ledger = new WorkerLedger(directory);
            var initial = ledger.Read().Mutation;
            var worker = new WorkerDispatch(ledger, new WorkerBrokerClient(reconnect), runtime, "fixture", false);
            await Assert.ThrowsAsync<HttpRequestException>(() => worker.PollAsync(ct));
            Assert.Equal((initial, null), ledger.Read());
            await Assert.ThrowsAsync<HttpRequestException>(() => worker.PollAsync(ct));
            var attached = ledger.Read().Claim!;
            Assert.Equal(primary.JobId, attached.JobId);
            Assert.Null(await runtime.Requests.GetRequestAsync(attached.Fence, ct));
            fence = attached.Fence;
            await worker.PollAsync(ct);

            while ((await runtime.Requests.GetRequestAsync(fence, ct))?.State != RequestState.Succeeded)
            {
                await Task.Delay(20, ct);
            }
        }

        using var resumed = fixture.Broker.ConnectWorker("primary", handler => new LoseResponse(handler, "/result"));
        await using var reopened = await WorkerRuntime.OpenAsync(directory, trust, [binding.Provider], [binding.Profile], ct);
        var recoveredLedger = new WorkerLedger(directory);
        Assert.Equal(fence, recoveredLedger.Read().Claim?.Fence);
        var resumedWorker = new WorkerDispatch(recoveredLedger, new WorkerBrokerClient(resumed), reopened, "fixture", false);
        await Assert.ThrowsAsync<HttpRequestException>(() => resumedWorker.PollAsync(ct));
        Assert.Equal(fence, recoveredLedger.Read().Claim?.Fence);
        await resumedWorker.PollAsync(ct);
        Assert.Null(recoveredLedger.Read().Claim);

        using var secondaryClient = fixture.Broker.ConnectWorker("secondary");
        var secondaryDirectory = directory + "-secondary";
        await using var secondaryRuntime = await WorkerRuntime.OpenAsync(secondaryDirectory, Guid.NewGuid(),
            [binding.Provider], [binding.Profile], ct);
        var secondaryLedger = new WorkerLedger(secondaryDirectory);
        var secondaryWorker = new WorkerDispatch(secondaryLedger, new WorkerBrokerClient(secondaryClient),
            secondaryRuntime, "fixture", false);
        await secondaryWorker.PollAsync(ct);
        var secondaryClaim = secondaryLedger.Read().Claim!;
        Assert.Equal(admitted.Jobs.Single(job => job.Lane == "secondary").JobId, secondaryClaim.JobId);
        while (secondaryLedger.Read().Claim is not null)
        {
            await secondaryWorker.PollAsync(ct);
            await Task.Delay(20, ct);
        }

        var status = await caller.GetFromJsonAsync<SessionStatus>($"{Sessions}/{admitted.SessionId}", ct);
        Assert.All(status!.Jobs, job => Assert.Equal("succeeded", job.State));
        var completed = status!.Jobs.Single(job => job.JobId == primary.JobId);
        Assert.Equal("succeeded", completed.State);
        Assert.Equal("confirmed-ended", completed.ExecutionCertainty);
        var requests = await reopened.Requests.ListRequestsAsync(primary.JobId, 2, null, ct);
        var receipt = Assert.Single(requests.Items);
        Assert.Equal(fence, receipt.RequestId);
        Assert.Equal("fixture output", receipt.Result?.Output);
        Assert.Equal(2, chat.Calls);
        Assert.Null(requests.NextCursor);

        await WorkerResultHttp.AssertCompletionReplayAsync(resumed, secondaryClient, admitted.SessionId, primary.JobId, fence, ct);
    }
}
