using System.Net.Http.Json;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.ProjectDecisionTests;

namespace Monstertacle.Hosting.Tests;

public sealed class DecisionPagingTests
{
    [Fact]
    public async Task MoreThanOnePageResumesInCommitOrderWithoutSkippingNewEvents()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        test.SetPolicy(decisionFeed: true);
        var parent = test.Parent;
        var expected = new List<Guid>();
        for (int index = 0; index < 33; index++)
        {
            if (index > 0)
            {
                using var start = await test.Owner.PostAsJsonAsync(Sessions, new StartSession(Guid.NewGuid(), "demo", "next parent"));
                start.EnsureSuccessStatusCode();
                parent = await test.Complete("primary", "succeeded", "parent");
                await test.Complete("secondary", "succeeded", "sibling");
            }
            var route = $"{Sessions}/{parent.SessionId}/jobs/{parent.JobId}/delegation";
            var handover = await test.Owner.GetFromJsonAsync<JobDelegation>(route);
            var request = new DelegateJob(Guid.NewGuid(), 0, handover!.ParentSha256, "secondary", "child");
            using var child = await test.Owner.PostAsJsonAsync(route, request);
            child.EnsureSuccessStatusCode();
            var failed = await test.Complete("secondary", "failed", "failed child");
            expected.Add(failed.JobId);
        }

        var first = await test.Owner.GetFromJsonAsync<DecisionPage>(Route);
        Assert.Equal(expected.Take(32), first!.Events.Select(item => item.ChildJobId));
        await test.RestartAsync();
        var last = await test.Owner.GetFromJsonAsync<DecisionPage>(Route + "?after=" + first.NextCursor);
        Assert.Equal(expected[^1], Assert.Single(last!.Events).ChildJobId);
        Assert.NotEqual(first.NextCursor, last.NextCursor);
    }
}
