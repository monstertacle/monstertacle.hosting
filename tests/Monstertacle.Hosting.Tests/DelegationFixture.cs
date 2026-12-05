using System.Net.Http.Json;
using System.Text.Json;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.WorkerResultHttp;

namespace Monstertacle.Hosting.Tests;

internal sealed class DelegationFixture : IAsyncDisposable
{
    internal BrokerFixture Host { get; } = new();
    internal HttpClient Owner { get; private set; } = null!;
    internal JobClaim Parent { get; private set; } = null!;
    internal string Route => $"{Sessions}/{Parent.SessionId}/jobs/{Parent.JobId}/delegation";

    internal async Task StartAsync(string parentState = "succeeded", Func<Task<JobClaim>>? originalWorker = null)
    {
        SetPolicy();
        foreach (var lane in new[] { "primary", "secondary" }) Host.Certificates.RegisterWorker(lane);
        Owner = await Host.Broker.StartAsync("first");
        using var start = await Owner.PostAsJsonAsync(Sessions, new StartSession(Guid.NewGuid(), "demo", "handover"));
        var session = await ReadStatus(start);
        Parent = originalWorker is null ? await Complete("primary", parentState, "parent evidence") : await originalWorker();
        await Complete("secondary", "succeeded", "sibling evidence");
        Assert.Equal(session.SessionId, Parent.SessionId);
    }

    internal void SetPolicy(bool pair = true, bool delegateGrant = true, bool accept = true, bool continueParent = false, string projectName = "demo", bool decisionFeed = false, bool alias = false)
    {
        var grants = new[] { "start", "read", "result", "artifact", "cancel" };
        if (decisionFeed) grants = [.. grants, "decision-feed"];
        var actions = accept ? grants.Append("accept-result").ToArray() : grants;
        var parent = delegateGrant ? [.. actions, "delegate"] : actions;
        if (continueParent) parent = [.. parent, "continue-parent"];
        Host.Policy.Write(JsonSerializer.Serialize(new
        {
            version = 1,
            projects = new[] { new { id = projectName, lanes = new[] { "primary", "secondary" },
                delegations = pair ? [new { parent = "primary", child = "secondary" }] : Array.Empty<object>() } },
            people = new[] { "first", "second" }.Select(person => new { id = person,
                identities = (alias && person == "first" ? new[] { person, "alias" } : [person]).Select(subject => new { issuer = Issuer, subject }),
                grants = new[] { "primary", "secondary" }.Select(lane =>
                    new { project = projectName, lane, actions = lane == "primary" ? parent : actions }) })
        }));
    }

    internal async Task<JobClaim> Complete(string lane, string state, string output)
    {
        using var worker = Host.Broker.ConnectWorker(lane);
        var claim = await Claim(worker, new(Guid.NewGuid()));
        using var dispatch = await worker.PostAsync(WorkerJobPath(claim) + "/dispatch", null);
        dispatch.EnsureSuccessStatusCode();
        await PublishAsync(worker, claim.SessionId, claim, state, [Output(output)], CancellationToken.None);
        return claim;
    }

    internal async Task<DelegateJob> Request()
    {
        var available = (await Owner.GetFromJsonAsync<JobDelegation>(Route))!;
        return new(Guid.NewGuid(), available.Revision, available.ParentSha256, "secondary", "review");
    }

    internal async Task<JobDelegation> Admit(DelegateJob request)
    {
        using var result = await Owner.PostAsJsonAsync(Route, request);
        result.EnsureSuccessStatusCode();
        return (await result.Content.ReadFromJsonAsync<JobDelegation>())!;
    }

    internal async Task RestartAsync(Action? whileStopped = null)
    {
        Owner.Dispose();
        await Host.Broker.StopAsync();
        whileStopped?.Invoke();
        Owner = await Host.Broker.StartAsync("first");
    }

    public async ValueTask DisposeAsync()
    {
        Owner?.Dispose();
        await Host.DisposeAsync();
    }
}
