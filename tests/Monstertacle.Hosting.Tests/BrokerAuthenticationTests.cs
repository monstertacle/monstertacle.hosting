using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.McpTestClient;

namespace Monstertacle.Hosting.Tests;

public sealed class BrokerAuthenticationTests
{
    [Fact]
    public async Task PublicIngressRequiresHumanGrantAndValidIssuerDiscovery()
    {
        await using var fixture = new BrokerFixture();
        fixture.Policy.SetPeople();
        using var broker = await fixture.Broker.StartAsync("allowed");
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Mcp.StartAsync(publicIngress: true));

        fixture.Policy.SetPeople("allowed");
        fixture.Issuer.MetadataIssuer = Issuer + "/different";
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Mcp.StartAsync(publicIngress: true));

        fixture.Issuer.MetadataIssuer = Issuer;
        fixture.Issuer.UseInvalidSigningKey = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Mcp.StartAsync(publicIngress: true));

        fixture.Issuer.UseInvalidSigningKey = false;
        await using var host = await fixture.Mcp.StartAsync(publicIngress: true, sharedPolicy: true);
        var origin = new Uri(host.Urls.Single());
        using var anonymous = fixture.Mcp.Connect(origin);
        using var readiness = await anonymous.GetAsync("/.well-known/hosting-ingress-readiness");
        Assert.Equal(HttpStatusCode.NoContent, readiness.StatusCode);
        using var denied = await anonymous.PostAsJsonAsync("/mcp", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var http = fixture.Mcp.Connect(origin, "allowed");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var mcp = await ConnectMcp(new Uri(origin, "/mcp"), http, deadline.Token);
        Assert.Contains(await mcp.ListToolsAsync(cancellationToken: deadline.Token), tool => tool.Name == "session_start");
        var project = new Dictionary<string, object?> { ["project"] = "demo" };
        var page = ReadMcp<SessionPage>(await mcp.CallToolAsync("session_list", project, cancellationToken: deadline.Token));
        Assert.Empty(page.Sessions);

        fixture.Policy.SetPeopleWithLanes(["allowed"], []);
        using var revoked = await http.PostAsJsonAsync("/mcp", new { method = "initialize" }, deadline.Token);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        using var metadata = await anonymous.GetAsync("/.well-known/oauth-protected-resource/mcp", deadline.Token);
        Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);

        fixture.Policy.SetPeople("allowed");
        var restored = ReadMcp<SessionPage>(await mcp.CallToolAsync("session_list", project, cancellationToken: deadline.Token));
        Assert.Empty(restored.Sessions);
    }
    [Fact]
    public async Task BrokerRequiresExactTokenAndDiscoveryIssuerAndThePinnedClientCertificate()
    {
        await using var fixture = new BrokerFixture();
        fixture.Policy.SetPeople("first");
        using var valid = await fixture.Broker.StartAsync("first");
        using var allowed = await valid.GetAsync($"{Sessions}?project=demo");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);

        using var otherKey = RSA.Create(2048);
        var invalidTokens = new[]
        {
            null,
            fixture.Issuer.Token("first", issuer: "https://other-issuer.example"),
            fixture.Issuer.Token("first", audience: Audience + "/"),
            fixture.Issuer.Token("first", scope: "different"),
            fixture.Issuer.Token("first", expired: true),
            fixture.Issuer.Token("first", signingKey: new RsaSecurityKey(otherKey)),
            fixture.Issuer.Token("first", algorithm: SecurityAlgorithms.RsaSha384)
        };
        foreach (var token in invalidTokens)
        {
            using var client = fixture.Broker.Connect(token);
            using var response = await client.GetAsync($"{Sessions}?project=demo");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var unpinned = fixture.Broker.Connect(fixture.Issuer.Token("first"), useEdgeCertificate: false);
        await Assert.ThrowsAsync<HttpRequestException>(() => unpinned.GetAsync($"{Sessions}?project=demo"));

        fixture.Issuer.MetadataIssuer = "https://other-issuer.example";
        fixture.Issuer.AdvanceClock();
        using var wrongDiscovery = await valid.GetAsync($"{Sessions}?project=demo");
        Assert.Equal(HttpStatusCode.Unauthorized, wrongDiscovery.StatusCode);
        Assert.Equal(1, fixture.Issuer.KeyRequests);
        await fixture.Broker.StopAsync();
    }
}
