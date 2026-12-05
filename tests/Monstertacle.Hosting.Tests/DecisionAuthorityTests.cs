using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModelContextProtocol.Client;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.ProjectDecisionTests;

namespace Monstertacle.Hosting.Tests;

public sealed class DecisionAuthorityTests
{
    [Fact]
    public async Task ReadOnlyBearerCanResumeExactlyItsRouteAndOriginatingIdentity()
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        await test.Admit(await test.Request());
        await test.Complete("secondary", "failed", "private fixture detail");
        using var ungranted = await test.Owner.GetAsync(Route);
        Assert.Equal(HttpStatusCode.NotFound, ungranted.StatusCode);
        ReadPolicy(test);
        await using var edge = await test.Host.Mcp.StartAsync();
        var endpoint = new Uri(new Uri(edge.Urls.Single()), "/mcp");
        using var http = test.Host.Mcp.Connect(endpoint, "first");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var mcp = await McpTestClient.ConnectMcp(endpoint, http, timeout.Token);
        var tools = await mcp.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.Contains(tools, tool => tool.Name == "project_decisions");
        var args = new Dictionary<string, object?> { ["project"] = "demo", ["parentLane"] = "primary", ["childLane"] = "secondary" };
        var invalid = new Dictionary<string, object?>(args) { ["parentLane"] = "two lanes" };
        Assert.True((await mcp.CallToolAsync("project_decisions", invalid, cancellationToken: timeout.Token)).IsError);
        var first = McpTestClient.ReadMcp<DecisionPage>(await mcp.CallToolAsync("project_decisions", args, cancellationToken: timeout.Token));
        var cursor = Assert.Single(first.Events).EventId;
        using var alias = test.Host.Broker.Connect(test.Host.Issuer.Token("alias"));
        using var other = test.Host.Broker.Connect(test.Host.Issuer.Token("second"));
        foreach (var reader in new[] { alias, other })
        {
            var empty = await reader.GetFromJsonAsync<DecisionPage>(Route);
            Assert.Empty(empty!.Events);
            using var foreign = await reader.GetAsync(Route + "?after=" + cursor);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        }
        var otherProject = Route.Replace("/demo/", "/other/");
        Assert.Empty((await test.Owner.GetFromJsonAsync<DecisionPage>(otherProject))!.Events);
        using var swapped = await test.Owner.GetAsync(otherProject + "?after=" + cursor);
        Assert.Equal(HttpStatusCode.NotFound, swapped.StatusCode);
        using var reversed = await test.Owner.GetAsync(Route.Replace("primary/secondary", "secondary/primary"));
        Assert.Equal(HttpStatusCode.NotFound, reversed.StatusCode);
        args["after"] = cursor;
        var emptyPage = McpTestClient.ReadMcp<DecisionPage>(await mcp.CallToolAsync("project_decisions", args, cancellationToken: timeout.Token));
        Assert.Empty(emptyPage.Events);
        ReadPolicy(test, grantBoth: false);
        Assert.True((await mcp.CallToolAsync("project_decisions", args, cancellationToken: timeout.Token)).IsError);
        ReadPolicy(test, route: false);
        using var revoked = await test.Owner.GetAsync(Route + "?after=" + cursor);
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        test.Host.Policy.Write(null);
        using var noPolicy = await test.Owner.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Forbidden, noPolicy.StatusCode);
    }

    private static void ReadPolicy(DelegationFixture test, bool grantBoth = true, bool route = true)
    {
        var projects = new[] { "demo", "other" };
        var lanes = new[] { "primary", "secondary" };
        test.Host.Policy.Write(JsonSerializer.Serialize(new
        {
            version = 1,
            projects = projects.Select(id => new { id, lanes, delegations = route ? [new { parent = lanes[0], child = lanes[1] }] : Array.Empty<object>() }),
            people = new[] { "first", "second" }.Select(person => new
            {
                id = person, identities = (person == "first" ? new[] { "first", "alias" } : ["second"])
                    .Select(subject => new { issuer = Issuer, subject }),
                grants = from project in projects from lane in lanes select new
                { project, lane, actions = grantBoth || lane == "primary" ? new[] { "read", "decision-feed" } : ["read"] }
            })
        }));
    }
}
