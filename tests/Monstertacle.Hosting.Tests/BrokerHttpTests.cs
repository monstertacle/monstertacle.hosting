using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using Monstertacle.Hosting.Security;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.McpTestClient;
using static Monstertacle.Hosting.Tests.WorkloadExchangeFixture;

namespace Monstertacle.Hosting.Tests;

public sealed class BrokerHttpTests
{
    [HostedGitHubFact]
    public async Task HostedGitHubOidcSmoke()
    {
        const string repositoryId = "1465946281";
        const string main = "refs/heads/main";
        const string workflow = "monstertacle/monstertacle.hosting/.github/workflows/hosting-oidc-smoke.yml@" + main;
        const string eventName = "workflow_dispatch";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        using var githubHttp = Tool.TokenExchange.CreateClient(Tool.TokenExchange.CreateHandler());
        var assertion = await Tool.TokenExchange.GetAssertionAsync(githubHttp,
            Environment.GetEnvironmentVariable("ACTIONS_ID_TOKEN_REQUEST_URL"),
            Environment.GetEnvironmentVariable("ACTIONS_ID_TOKEN_REQUEST_TOKEN"), AssertionAudience, ct);
        var discovery = new IssuerDiscovery(GitHubWorkloadTrust.Issuer, githubHttp, TimeProvider.System);
        var configuration = await discovery.GetConfigurationAsync(ct);
        Task<IEnumerable<SecurityKey>> GetKeys(CancellationToken _) => Task.FromResult<IEnumerable<SecurityKey>>(configuration.SigningKeys);

        await using (var wrongWorkflow = new BrokerFixture())
        {
            var wrongTrust = new GitHubWorkloadTrust(AssertionAudience, new(repositoryId,
                workflow.Replace("hosting-oidc-smoke.yml", "other-workflow.yml", StringComparison.Ordinal), main, eventName));
            await using var wrongExchange = await wrongWorkflow.Workload.StartAsync(GetKeys, wrongTrust);
            using var wrongHttp = wrongWorkflow.Mcp.Connect(wrongExchange.Endpoint);
            using var denied = await Exchange(wrongHttp, wrongExchange.Endpoint, assertion);
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
            Assert.Equal("invalid_grant", (await denied.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("error").GetString());
        }

        await using var fixture = new BrokerFixture();
        var trust = new GitHubWorkloadTrust(AssertionAudience, new(repositoryId, workflow, main, eventName));
        await using var exchange = await fixture.Workload.StartAsync(GetKeys, trust);
        using var exchangeHttp = fixture.Mcp.Connect(exchange.Endpoint);
        var accessToken = await Tool.TokenExchange.ExchangeAsync(exchangeHttp, exchange.Endpoint, assertion, new Uri(Audience), WorkloadScope, ct);
        fixture.Workload.SetPolicy(DateTimeOffset.UtcNow.AddMinutes(5));
        using var broker = await fixture.Broker.StartAsync(WorkloadSubject);
        await using var host = await fixture.Mcp.StartAsync();
        var endpoint = new Uri(new Uri(host.Urls.Single()), "/mcp");
        var mutation = Guid.NewGuid();
        var start = new Dictionary<string, object?> { ["mutationId"] = mutation, ["project"] = "demo", ["task"] = "OIDC smoke" };
        using var anonymous = fixture.Mcp.Connect(endpoint);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name = "session_start", arguments = start } })
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        using var rejected = await anonymous.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.False(fixture.State.HasAdmission(mutation));

        using var authenticated = fixture.Mcp.ConnectToken(endpoint, accessToken);
        await using var client = await ConnectMcp(endpoint, authenticated, ct);
        var admitted = ReadMcpStatus(await client.CallToolAsync("session_start", start, cancellationToken: ct));
        Assert.NotEqual(Guid.Empty, admitted.SessionId);
        Assert.True(fixture.State.HasAdmission(mutation));
    }
}
