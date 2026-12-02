using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Monstertacle.Hosting.Contracts;
using System.Security.Cryptography;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Tokens;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;
using static Monstertacle.Hosting.Tests.McpTestClient;
using static Monstertacle.Hosting.Tests.WorkloadExchangeFixture;

namespace Monstertacle.Hosting.Tests;

public sealed class BrokerWorkloadTests
{
    [Fact]
    public async Task ExchangeVerifiesGitHubAssertionAndIssuesOnlyForTheBoundResource()
    {
        await using var fixture = new BrokerFixture();
        using var github = RSA.Create(2048);
        using var wrongKey = RSA.Create(2048);
        await using var exchange = await fixture.Workload.StartAsync(_ =>
            Task.FromResult<IEnumerable<SecurityKey>>([new RsaSecurityKey(github) { KeyId = "github" }]));
        using var http = fixture.Mcp.Connect(exchange.Endpoint);

        using var accepted = await Exchange(http, exchange.Endpoint, Assertion(github));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.True(accepted.Headers.CacheControl?.NoStore);
        var token = await accepted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Bearer", token.GetProperty("token_type").GetString());
        Assert.Equal(120, token.GetProperty("expires_in").GetInt32());
        var issued = new JwtSecurityTokenHandler().ReadJwtToken(token.GetProperty("access_token").GetString());
        Assert.Equal(exchange.Issuer, issued.Issuer);
        Assert.Equal(Audience, Assert.Single(issued.Audiences));
        Assert.Equal(WorkloadSubject, issued.Subject);

        foreach (var assertion in new[]
        {
            Assertion(github, new(Workflow: TrustedWorkflow.Replace("trusted.yml", "other.yml", StringComparison.Ordinal))),
            Assertion(github, new(Repository: "7654321")),
            Assertion(github, new(Branch: "refs/heads/other")),
            Assertion(github, new(EventName: "pull_request")),
            Assertion(github, new(EventName: "pull_request_target")),
            Assertion(github, new(Environment: "other")),
            Assertion(github, new(JobWorkflow: TrustedWorkflow.Replace("trusted.yml", "reusable.yml", StringComparison.Ordinal))),
            Assertion(github, issuer: "https://wrong.example"),
            Assertion(github, audience: "urn:hosting:wrong"),
            Assertion(github, expired: true),
            Assertion(wrongKey)
        })
        {
            using var denied = await Exchange(http, exchange.Endpoint, assertion);
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
            var error = await denied.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("invalid_grant", error.GetProperty("error").GetString());
            Assert.False(error.TryGetProperty("access_token", out _));
        }

        using var wrongResource = await Exchange(http, exchange.Endpoint, Assertion(github), "https://wrong.example/mcp");
        Assert.Equal(HttpStatusCode.BadRequest, wrongResource.StatusCode);
    }

    [Fact]
    public async Task WorkloadCanRecoverOnlyItsAdmissionAndRevocationDeniesReplayAndDispatch()
    {
        await using var fixture = new BrokerFixture();
        using var github = RSA.Create(2048);
        await using var exchange = await fixture.Workload.StartAsync(_ =>
            Task.FromResult<IEnumerable<SecurityKey>>([new RsaSecurityKey(github) { KeyId = "github" }]));
        using var authorityHttp = fixture.Mcp.Connect(exchange.Endpoint);
        using var issued = await Exchange(authorityHttp, exchange.Endpoint, Assertion(github));
        issued.EnsureSuccessStatusCode();
        var accessToken = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access_token").GetString()!;
        fixture.Workload.SetPolicy(DateTimeOffset.UtcNow.AddMinutes(10));
        fixture.Certificates.RegisterWorker("primary");
        using var human = await fixture.Broker.StartAsync(WorkloadSubject);
        await using var host = await fixture.Mcp.StartAsync();
        var endpoint = new Uri(new Uri(host.Urls.Single()), "/mcp");
        using var http = fixture.Mcp.ConnectToken(endpoint, accessToken);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var client = await ConnectMcp(endpoint, http, ct);
        using var wrongKey = RSA.Create(2048);
        var rejectedTokens = new (string? Token, HttpStatusCode Status)[]
        {
            (null, HttpStatusCode.Unauthorized),
            (Assertion(github), HttpStatusCode.Unauthorized),
            (exchange.Sign(tokenIssuer: "https://wrong.example"), HttpStatusCode.Unauthorized),
            (exchange.Sign(audience: Audience + "/"), HttpStatusCode.Unauthorized),
            (exchange.Sign(expired: true), HttpStatusCode.Unauthorized),
            (exchange.Sign(otherKey: wrongKey), HttpStatusCode.Unauthorized),
            (exchange.Sign(tokenSubject: "unlisted-workload"), HttpStatusCode.Forbidden)
        };
        foreach (var (token, status) in rejectedTokens)
        {
            var invalidMutation = Guid.NewGuid();
            using var edgeCaller = fixture.Mcp.ConnectToken(endpoint, token);
            using var brokerCaller = fixture.Broker.Connect(token);
            using var edgeRejection = await SendMcp(edgeCaller, endpoint, "tools/call",
                new { name = "session_start", arguments = new { mutationId = invalidMutation, project = "demo", task = "fixture" } }, ct);
            using var brokerRejection = await brokerCaller.PostAsJsonAsync(Sessions, new StartSession(invalidMutation, "demo", "fixture"), ct);
            Assert.Equal(status, edgeRejection.StatusCode);
            Assert.Equal(status, brokerRejection.StatusCode);
            Assert.False(fixture.State.HasAdmission(invalidMutation));
        }

        using var productionHandler = (HttpClientHandler)Tool.TokenExchange.CreateHandler();
        fixture.Certificates.Pin(productionHandler);
        using var redirectHttp = Tool.TokenExchange.CreateClient(productionHandler, disposeHandler: false);
        await Assert.ThrowsAsync<Tool.ToolException>(() => Tool.TokenExchange.ExchangeAsync(redirectHttp,
            exchange.RedirectEndpoint, Assertion(github), new Uri(Audience), WorkloadScope, ct));
        var redirectedMutation = Guid.NewGuid();
        var (redirectExit, redirectBody) = await fixture.Workload.RunToolAsync(
            ["submit", redirectedMutation.ToString("D"), "fixture"], endpoint, exchange.RedirectEndpoint, Assertion(github));
        Assert.Equal(1, redirectExit);
        Assert.Equal("Token exchange failed.", redirectBody.GetProperty("error").GetString());
        Assert.Equal(0, exchange.RedirectTargetRequests);
        Assert.False(fixture.State.HasAdmission(redirectedMutation));

        var deniedId = Guid.NewGuid();
        var denied = new Dictionary<string, object?> { ["mutationId"] = deniedId, ["project"] = "other", ["task"] = "fixture" };
        Assert.True((await client.CallToolAsync("session_start", denied, cancellationToken: ct)).IsError);
        Assert.False(fixture.State.HasAdmission(deniedId));

        var mutation = Guid.NewGuid();
        var start = new Dictionary<string, object?> { ["mutationId"] = mutation, ["project"] = "demo", ["task"] = "fixture" };
        var session = ReadMcpStatus(await client.CallToolAsync("session_start", start, cancellationToken: ct));
        using var anonymous = fixture.Mcp.Connect(endpoint);
        foreach (var (method, parameters) in new (string, object)[]
        {
            ("initialize", new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "fixture", version = "1" } }),
            ("tools/list", new { }),
            ("tools/call", new { name = "session_start", arguments = start })
        })
        {
            using var allowed = await SendMcp(http, endpoint, method, parameters, ct);
            using var unauthorized = await SendMcp(anonymous, endpoint, method, parameters, ct);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        }
        using var liveness = await anonymous.GetAsync("/health/live", ct);
        Assert.Equal(HttpStatusCode.NoContent, liveness.StatusCode);
        using var metadata = await anonymous.GetAsync("/.well-known/oauth-protected-resource/mcp", ct);
        Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
        var lookup = new Dictionary<string, object?> { ["mutationId"] = mutation, ["project"] = "demo" };
        Assert.Equal(session.SessionId, ReadMcpStatus(await client.CallToolAsync("session_lookup", lookup, cancellationToken: ct)).SessionId);
        foreach (var command in new[]
        {
            new[] { "submit", mutation.ToString("D"), "fixture" },
            new[] { "status", session.SessionId.ToString("D") },
            new[] { "lookup", mutation.ToString("D") }
        })
        {
            var (exit, body) = await fixture.Workload.RunToolAsync(command, endpoint, exchange.Endpoint, Assertion(github));
            Assert.True(exit == 0, exit == 0 ? null : body.GetProperty("error").GetString());
            Assert.Equal(session.SessionId, body.GetProperty("sessionId").GetGuid());
        }
        using var humanRead = await human.GetAsync($"{Sessions}/{session.SessionId}", ct);
        Assert.Equal(HttpStatusCode.NotFound, humanRead.StatusCode);

        using var worker = fixture.Broker.ConnectWorker("primary");
        var claim = await Claim(worker, new ClaimJob(Guid.NewGuid()));
        var dispatch = $"{WorkerJobPath(claim)}/dispatch";
        fixture.Workload.SetPolicy(DateTimeOffset.UtcNow.AddMinutes(-1));
        using var expired = await worker.PostAsync(dispatch, null, ct);
        Assert.Equal(HttpStatusCode.Forbidden, expired.StatusCode);
        var expiredMutation = Guid.NewGuid();
        Assert.True((await client.CallToolAsync("session_start", new Dictionary<string, object?>(start)
            { ["mutationId"] = expiredMutation }, cancellationToken: ct)).IsError);
        Assert.False(fixture.State.HasAdmission(expiredMutation));
        fixture.Workload.SetPolicy(null);
        using var revoked = await worker.PostAsync(dispatch, null, ct);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        Assert.True((await client.CallToolAsync("session_start", start, cancellationToken: ct)).IsError);
        var revokedMutation = Guid.NewGuid();
        Assert.True((await client.CallToolAsync("session_start", new Dictionary<string, object?>(start)
            { ["mutationId"] = revokedMutation }, cancellationToken: ct)).IsError);
        Assert.False(fixture.State.HasAdmission(revokedMutation));
        Assert.True((await client.CallToolAsync("session_lookup", lookup, cancellationToken: ct)).IsError);
    }

}
