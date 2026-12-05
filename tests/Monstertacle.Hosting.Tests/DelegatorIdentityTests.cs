using System.Net.Http.Json;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.ProjectDecisionTests;

namespace Monstertacle.Hosting.Tests;

public sealed class DelegatorIdentityTests
{
    [Fact]
    public async Task OriginalDelegatingSubjectKeepsItsFeedWhenTheParentStartedUnderAnotherLogin()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        test.SetPolicy(decisionFeed: true, alias: true);
        using var delegateLogin = test.Host.Broker.Connect(test.Host.Issuer.Token("alias"));
        using var submitted = await delegateLogin.PostAsJsonAsync(test.Route, await test.Request());
        submitted.EnsureSuccessStatusCode();
        var failed = await test.Complete("secondary", "failed", "same person, separate subject");
        var page = await delegateLogin.GetFromJsonAsync<DecisionPage>(Route);
        Assert.Equal(failed.JobId, Assert.Single(page!.Events).ChildJobId);
        Assert.Empty((await test.Owner.GetFromJsonAsync<DecisionPage>(Route))!.Events);
    }
}
