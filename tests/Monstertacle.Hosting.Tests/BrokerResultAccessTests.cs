using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;
using static Monstertacle.Hosting.Tests.McpTestClient;
using static Monstertacle.Hosting.Tests.WorkerResultHttp;

namespace Monstertacle.Hosting.Tests;

public sealed class BrokerResultAccessTests
{
    [Fact]
    public async Task ResultAccessVerifiesPartialResultsArtifactsAndRevocationAcrossHttpsAndMcp()
    {
        await using var fixture = new BrokerFixture();
        fixture.Policy.SetPeople("first", "second");
        fixture.Certificates.RegisterWorker("primary");
        fixture.Certificates.RegisterWorker("secondary");
        using var caller = await fixture.Broker.StartAsync("first");
        using var other = fixture.Broker.Connect(fixture.Issuer.Token("second"));
        using var primary = fixture.Broker.ConnectWorker("primary");
        using var secondary = fixture.Broker.ConnectWorker("secondary");
        await using var edge = await fixture.Mcp.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;

        using var started = await caller.PostAsJsonAsync(Sessions, new StartSession(Guid.NewGuid(), "demo", "fixture"), ct);
        var admitted = await ReadStatus(started);
        var first = await Claim(primary, new(Guid.NewGuid()));
        var second = await Claim(secondary, new(Guid.NewGuid()));
        var firstPath = WorkerJobPath(first);
        var secondPath = WorkerJobPath(second);
        using var firstDispatch = await primary.PostAsync($"{firstPath}/dispatch", null, ct);
        using var secondDispatch = await secondary.PostAsync($"{secondPath}/dispatch", null, ct);
        firstDispatch.EnsureSuccessStatusCode();
        secondDispatch.EnsureSuccessStatusCode();

        var artifact = Output("verified answer");
        await PublishAsync(primary, admitted.SessionId, first, "succeeded", [artifact], ct);
        var resultPath = $"{Sessions}/{admitted.SessionId}/result";
        var artifactPath = $"{Sessions}/{admitted.SessionId}/jobs/{first.JobId}/artifacts/{artifact.Name}";
        var partial = (await caller.GetFromJsonAsync<VerifiedSessionResult>(resultPath, ct))!;
        Assert.False(partial.Manifest.Complete);
        Assert.Equal("dispatch-authorized", partial.Manifest.Jobs.Single(job => job.Status.JobId == second.JobId).Status.State);
        var acceptance = new AcceptResult(Guid.NewGuid(), partial.Sha256);
        using var partialAcceptance = await caller.PostAsJsonAsync($"{resultPath}/accept", acceptance, ct);
        Assert.Equal(HttpStatusCode.Conflict, partialAcceptance.StatusCode);

        await PublishAsync(secondary, admitted.SessionId, second, "failed", [], ct);
        var complete = (await caller.GetFromJsonAsync<VerifiedSessionResult>(resultPath, ct))!;
        Assert.True(complete.Manifest.Complete);
        Assert.NotEqual(partial.Sha256, complete.Sha256);
        Assert.Equal("failed", complete.Manifest.Jobs.Single(job => job.Status.JobId == second.JobId).Status.State);

        var content = (await caller.GetFromJsonAsync<ArtifactContent>(artifactPath, ct))!;
        Assert.Equal(artifact.Content, content.Content);
        Assert.Equal(content.Artifact.Sha256, Convert.ToHexStringLower(SHA256.HashData(content.Content)));
        using var crossOwner = await other.GetAsync(artifactPath, ct);
        Assert.Equal(HttpStatusCode.NotFound, crossOwner.StatusCode);

        var endpoint = new Uri(new Uri(edge.Urls.Single()), "/mcp");
        using var http = fixture.Mcp.Connect(endpoint, "first");
        await using var mcp = await ConnectMcp(endpoint, http, ct);
        var args = new Dictionary<string, object?> { ["sessionId"] = admitted.SessionId };
        var mcpResult = ReadMcp<VerifiedSessionResult>(await mcp.CallToolAsync("session_result", args, cancellationToken: ct));
        Assert.Equal(complete.Sha256, mcpResult.Sha256);
        var artifactArgs = new Dictionary<string, object?>(args) { ["jobId"] = first.JobId, ["name"] = artifact.Name };
        var mcpArtifact = ReadMcp<ArtifactContent>(await mcp.CallToolAsync("session_artifact", artifactArgs, cancellationToken: ct));
        Assert.Equal(artifact.Content, mcpArtifact.Content);

        acceptance = acceptance with { Sha256 = complete.Sha256 };
        var acceptArgs = new Dictionary<string, object?>(args) { ["mutationId"] = acceptance.MutationId, ["sha256"] = acceptance.Sha256 };
        var receipt = ReadMcp<ResultAcceptance>(await mcp.CallToolAsync("session_accept_result", acceptArgs, cancellationToken: ct));
        using var identical = await caller.PostAsJsonAsync($"{resultPath}/accept", acceptance, ct);
        Assert.Equal(receipt, await identical.Content.ReadFromJsonAsync<ResultAcceptance>(ct));
        using var changed = await caller.PostAsJsonAsync($"{resultPath}/accept", acceptance with { Sha256 = partial.Sha256 }, ct);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);

        fixture.Policy.SetPeopleWithLanes(["first", "second"], ["secondary"]);
        using var revoked = await caller.GetAsync(artifactPath, ct);
        using var revokedReplay = await caller.PostAsJsonAsync($"{resultPath}/accept", acceptance, ct);
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, revokedReplay.StatusCode);
        Assert.True((await mcp.CallToolAsync("session_result", args, cancellationToken: ct)).IsError);
        Assert.True((await mcp.CallToolAsync("session_artifact", artifactArgs, cancellationToken: ct)).IsError);
        Assert.True((await mcp.CallToolAsync("session_accept_result", acceptArgs, cancellationToken: ct)).IsError);

        fixture.Policy.SetPeople("first", "second");
        fixture.State.CorruptArtifact(first.JobId);
        using var corruptRead = await caller.GetAsync(artifactPath, ct);
        using var corruptReplay = await caller.PostAsJsonAsync($"{resultPath}/accept", acceptance, ct);
        Assert.Equal(HttpStatusCode.InternalServerError, corruptRead.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, corruptReplay.StatusCode);
    }
}
