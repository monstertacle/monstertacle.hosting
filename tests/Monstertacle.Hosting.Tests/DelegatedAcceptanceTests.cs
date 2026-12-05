using System.Net;
using System.Net.Http.Json;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.McpTestClient;

namespace Monstertacle.Hosting.Tests;

public sealed class DelegatedAcceptanceTests
{
    [Fact]
    public async Task McpCreatesAndExplicitlyAcceptsVerifiedEvidenceAcrossRestart()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var request = await test.Request();
        await using var edge = await test.Host.Mcp.StartAsync();
        var endpoint = new Uri(new Uri(edge.Urls.Single()), "/mcp");
        using var http = test.Host.Mcp.Connect(endpoint, "first");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        await using var mcp = await ConnectMcp(endpoint, http, ct);
        var args = new Dictionary<string, object?> { ["sessionId"] = test.Parent.SessionId, ["jobId"] = test.Parent.JobId };
        var parent = ReadMcp<JobDelegation>(await mcp.CallToolAsync("job_delegation", args, cancellationToken: ct));
        Assert.Equal(request.ParentSha256, parent.ParentSha256);
        args["request"] = request;
        var pending = ReadMcp<JobDelegation>(await mcp.CallToolAsync("job_delegate", args, cancellationToken: ct));
        var child = await test.Complete("secondary", "succeeded", "child evidence");
        Assert.Equal(pending.ChildSessionId, child.SessionId);
        var resultPath = $"{Sessions}/{child.SessionId}/result";
        var evidence = (await test.Owner.GetFromJsonAsync<VerifiedSessionResult>(resultPath, ct))!;
        var decision = new AcceptDelegatedJob(Guid.NewGuid(), pending.Revision, child.SessionId, evidence.Sha256);
        using var generic = await test.Owner.PostAsJsonAsync(resultPath + "/accept", new AcceptResult(Guid.NewGuid(), evidence.Sha256), ct);
        generic.EnsureSuccessStatusCode();
        Assert.Equal(pending, await test.Owner.GetFromJsonAsync<JobDelegation>(test.Route, ct));
        args["request"] = decision;
        var accepted = ReadMcp<JobDelegation>(await mcp.CallToolAsync("job_accept_child", args, cancellationToken: ct));
        Assert.Equal(2, accepted.Revision);
        Assert.Equal(evidence.Sha256, accepted.AcceptedSha256);

        await test.RestartAsync();
        var acceptPath = test.Route + "/accept";
        using var repeat = await test.Owner.PostAsJsonAsync(acceptPath, decision, ct);
        Assert.Equal(accepted, await repeat.Content.ReadFromJsonAsync<JobDelegation>(ct));
        Assert.Equal(pending, await test.Admit(request));
        using var second = await test.Owner.PostAsJsonAsync(acceptPath, decision with { MutationId = Guid.NewGuid() }, ct);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        test.SetPolicy(accept: false);
        using var revoked = await test.Owner.PostAsJsonAsync(acceptPath, decision, ct);
        using var revokedRead = await test.Owner.GetAsync(test.Route, ct);
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, revokedRead.StatusCode);
        test.SetPolicy();
        test.Host.State.CorruptArtifact(child.JobId);
        using var corrupt = await test.Owner.PostAsJsonAsync(acceptPath, decision, ct);
        Assert.Equal(HttpStatusCode.InternalServerError, corrupt.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentOwnersOfTheSameHandoverRecordOneDecision(bool identicalMutation)
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        await test.Admit(await test.Request());
        var child = await test.Complete("secondary", "succeeded", "child evidence");
        var result = await test.Owner.GetFromJsonAsync<VerifiedSessionResult>($"{Sessions}/{child.SessionId}/result");
        var first = new AcceptDelegatedJob(Guid.NewGuid(), 1, child.SessionId, result!.Sha256);
        var second = identicalMutation ? first : first with { MutationId = Guid.NewGuid() };
        var replies = await Task.WhenAll(new[] { first, second }.Select(request =>
            test.Owner.PostAsJsonAsync(test.Route + "/accept", request)));
        try
        {
            Assert.Equal(identicalMutation ? 2 : 1, replies.Count(reply => reply.IsSuccessStatusCode));
            Assert.Equal(identicalMutation ? 0 : 1, replies.Count(reply => reply.StatusCode == HttpStatusCode.Conflict));
            var accepted = await test.Owner.GetFromJsonAsync<JobDelegation>(test.Route);
            Assert.Equal(2, accepted!.Revision);
            Assert.Contains(accepted.AcceptanceMutationId!.Value, new[] { first.MutationId, second.MutationId });
        }
        finally { foreach (var reply in replies) reply.Dispose(); }
    }

    [Theory]
    [InlineData("succeeded")]
    [InlineData("failed")]
    public async Task WrongRevisionChildDigestAndFailedEvidenceCannotAdvanceParent(string state)
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var pending = await test.Admit(await test.Request());
        var child = await test.Complete("secondary", state, "outcome");
        var result = await test.Owner.GetFromJsonAsync<VerifiedSessionResult>($"{Sessions}/{child.SessionId}/result");
        var decision = new AcceptDelegatedJob(Guid.NewGuid(), 1, child.SessionId, result!.Sha256);
        var attempts = new List<AcceptDelegatedJob> { decision with { ExpectedRevision = 0 },
            decision with { ChildSessionId = test.Parent.SessionId }, decision with { Sha256 = new string('0', 64) } };
        if (state == "failed") attempts.Add(decision);
        foreach (var attempt in attempts)
        {
            using var refused = await test.Owner.PostAsJsonAsync(test.Route + "/accept", attempt);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        }
        Assert.Equal(pending, await test.Owner.GetFromJsonAsync<JobDelegation>(test.Route));
    }
}
