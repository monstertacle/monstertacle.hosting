using System.Net.Http.Json;
using Microsoft.Agents.AI;
using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.WorkerHost;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;

namespace Monstertacle.Hosting.Tests;

public sealed class DelegatedWorkerTests
{
    [Fact]
    public async Task ConfiguredWorkerExecutesOneDelegatedInstructionAndPublishesItsEvidence()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var request = await test.Request();
        var pending = await test.Admit(request);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        using var chat = new FixtureChatClient(request.Task, "verified child response");
        var agent = new ChatClientAgent(chat, new ChatClientAgentOptions { Id = "fixture-agent", Name = "fixture" });
        var registered = WorkerRegistration.AgentFramework("fixture", "fixture-provider", "fixture-model", "1",
            new() { AdapterId = "fixture-adapter" }, _ => agent);
        var directory = test.Host.State.WorkerDirectory;
        await using var runtime = await WorkerRuntime.OpenAsync(directory, Guid.NewGuid(), [registered.Provider], [registered.Profile], ct);
        var ledger = new WorkerLedger(directory);
        using var client = test.Host.Broker.ConnectWorker("secondary");
        var worker = new WorkerDispatch(ledger, new WorkerBrokerClient(client), runtime, "fixture", false);
        await worker.PollAsync(ct);
        var claim = ledger.Read().Claim!;
        Assert.Equal(pending.ChildSessionId, claim.SessionId);
        while (ledger.Read().Claim is not null)
        {
            await worker.PollAsync(ct);
            await Task.Delay(20, ct);
        }

        Assert.Equal(pending, await test.Admit(request));
        await worker.PollAsync(ct);
        Assert.Null(ledger.Read().Claim);
        Assert.Equal(1, chat.Calls);
        var result = (await test.Owner.GetFromJsonAsync<VerifiedSessionResult>($"{Sessions}/{claim.SessionId}/result", ct))!;
        var decision = new AcceptDelegatedJob(Guid.NewGuid(), 1, claim.SessionId, result.Sha256);
        using var response = await test.Owner.PostAsJsonAsync(test.Route + "/accept", decision, ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal(2, (await response.Content.ReadFromJsonAsync<JobDelegation>(ct))!.Revision);
    }
}
