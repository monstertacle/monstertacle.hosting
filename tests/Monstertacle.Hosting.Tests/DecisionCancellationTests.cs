using System.Net.Http.Json;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.ProjectDecisionTests;

namespace Monstertacle.Hosting.Tests;

public sealed class DecisionCancellationTests
{
    [Theory]
    [InlineData("cancelled", false)]
    [InlineData("failed", true)]
    public async Task CancellationIntentAndWorkerOutcomeRemainSeparate(string state, bool requiresDecision)
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        await test.Admit(await test.Request());
        test.SetPolicy(decisionFeed: true);
        using var worker = test.Host.Broker.ConnectWorker("secondary");
        var child = await Claim(worker, new(Guid.NewGuid()));
        using var dispatch = await worker.PostAsync(WorkerJobPath(child) + "/dispatch", null);
        dispatch.EnsureSuccessStatusCode();
        using var cancel = await test.Owner.PostAsJsonAsync($"{Sessions}/{child.SessionId}/cancel", new CancelSession(Guid.NewGuid()));
        cancel.EnsureSuccessStatusCode();
        Assert.Empty((await test.Owner.GetFromJsonAsync<DecisionPage>(Route))!.Events);
        using var result = await worker.PostAsJsonAsync(WorkerJobPath(child) + "/observation", new JobObservation(state, "not-started"));
        result.EnsureSuccessStatusCode();
        var page = await test.Owner.GetFromJsonAsync<DecisionPage>(Route);
        if (requiresDecision)
            Assert.Equal((state, "not-started"), (Assert.Single(page!.Events).State, page.Events[0].Certainty));
        else
            Assert.Empty(page!.Events);
    }
}
