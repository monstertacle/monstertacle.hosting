using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;
using static Monstertacle.Hosting.Tests.McpTestClient;

namespace Monstertacle.Hosting.Tests;

public sealed class BrokerSessionTests
{
    [Fact]
    public async Task ConcurrentStartsAndReconnectHaveOneDurableAdmission()
    {
        await using var fixture = new BrokerFixture();
        fixture.Policy.SetPeople("first", "second");
        var start = new StartSession(Guid.NewGuid(), "demo", "fixture");
        SessionStatus admitted;
        using (var client = await fixture.Broker.StartAsync("first"))
        {
            var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.PostAsJsonAsync(Sessions, start)));
            try
            {
                Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.Created);
                Assert.Equal(7, attempts.Count(response => response.StatusCode == HttpStatusCode.OK));
                var receipts = await Task.WhenAll(attempts.Select(ReadStatus));
                admitted = receipts[0];
                Assert.All(receipts, receipt =>
                {
                    Assert.Equal(admitted.SessionId, receipt.SessionId);
                    Assert.Equal(admitted.Jobs.ToArray(), receipt.Jobs.ToArray());
                });
            }
            finally
            {
                foreach (var response in attempts)
                {
                    response.Dispose();
                }
            }
        }

        await fixture.Broker.StopAsync();
        using var reconnected = await fixture.Broker.StartAsync("first");
        using var status = await reconnected.GetAsync($"{Sessions}/{admitted.SessionId}");
        using var lookup = await reconnected.GetAsync($"{Sessions}/by-mutation/demo/{start.MutationId}");
        using var replay = await reconnected.PostAsJsonAsync(Sessions, start);
        using var conflict = await reconnected.PostAsJsonAsync(Sessions, start with { Task = "changed" });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        foreach (var response in new[] { status, lookup, replay })
        {
            var recovered = await ReadStatus(response);
            Assert.Equal(admitted.SessionId, recovered.SessionId);
            Assert.Equal(admitted.Jobs.ToArray(), recovered.Jobs.ToArray());
        }

        var page = await reconnected.GetFromJsonAsync<SessionPage>($"{Sessions}?project=demo&limit=1");
        Assert.Equal(admitted.SessionId, Assert.Single(page!.Sessions).SessionId);
        Assert.Null(page.NextAfter);
        await fixture.Broker.StopAsync();
    }

    [Fact]
    public async Task ValidUnlistedSubjectAndRevokedSubjectAreDeniedByBroker()
    {
        await using var fixture = new BrokerFixture();
        fixture.Policy.SetPeople("first", "second");
        using var first = await fixture.Broker.StartAsync("first");
        using var second = fixture.Broker.Connect(fixture.Issuer.Token("second"));
        using var unlisted = fixture.Broker.Connect(fixture.Issuer.Token("unlisted"));
        var request = new StartSession(Guid.NewGuid(), "demo", "fixture");
        using var admission = await first.PostAsJsonAsync(Sessions, request);
        var original = await ReadStatus(admission);
        using var secondAdmission = await second.PostAsJsonAsync(Sessions, request);
        var separate = await ReadStatus(secondAdmission);
        Assert.NotEqual(original.SessionId, separate.SessionId);

        var status = $"{Sessions}/{original.SessionId}";
        var lookup = $"{Sessions}/by-mutation/demo/{request.MutationId}";
        using var isolated = await second.GetAsync(status);
        Assert.Equal(HttpStatusCode.NotFound, isolated.StatusCode);
        await AssertDenied(unlisted, request, status, lookup);

        fixture.Policy.SetPeopleWithLanes(["first", "second"], ["primary"]);
        using var revokedReplay = await first.PostAsJsonAsync(Sessions, request);
        using var revokedStatus = await first.GetAsync(status);
        using var revokedLookup = await first.GetAsync(lookup);
        Assert.Equal(HttpStatusCode.Forbidden, revokedReplay.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, revokedStatus.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, revokedLookup.StatusCode);
        var revokedList = await first.GetFromJsonAsync<SessionPage>($"{Sessions}?project=demo&limit=1");
        Assert.Empty(revokedList!.Sessions);
        Assert.Null(revokedList.NextAfter);

        fixture.Policy.SetPeople("second");
        await AssertDenied(first, request, status, lookup);
        using var stillAllowed = await second.GetAsync($"{Sessions}/{separate.SessionId}");
        Assert.Equal(HttpStatusCode.OK, stillAllowed.StatusCode);

        foreach (var policy in new[] { null, "", "{", """{"version":1,"projects":[],"people":[]}""" })
        {
            fixture.Policy.Write(policy);
            await AssertDenied(second, request, status, lookup);
        }

        await fixture.Broker.StopAsync();
    }

    [Fact]
    public async Task FreshMcpClientRecoversSessionAndBrokerRejectsStaleEdgeGrants()
    {
        await using var fixture = new BrokerFixture();
        fixture.Policy.SetPeople("first", "second");
        using var broker = await fixture.Broker.StartAsync("first");
        await using var host = await fixture.Mcp.StartAsync();
        var endpoint = new Uri(new Uri(host.Urls.Single()), "/mcp");
        using var transport = fixture.Mcp.Connect(endpoint);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var metadata = await transport.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/mcp", ct);
        Assert.Equal(Audience, metadata.GetProperty("resource").GetString());
        Assert.Equal(Issuer, metadata.GetProperty("authorization_servers")[0].GetString());

        using var missing = await transport.PostAsJsonAsync(endpoint, new { }, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Contains("resource_metadata=\"https://hosting.example/.well-known/oauth-protected-resource/mcp\"",
            missing.Headers.WwwAuthenticate.ToString());
        var deniedMutation = Guid.NewGuid();
        using var unlisted = fixture.Mcp.Connect(endpoint, "unlisted");
        foreach (var message in new[]
        {
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"fixture","version":"1"}}}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"session_list","arguments":{"project":"demo"}}}""",
            JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 4, method = "tools/call", @params = new
            {
                name = "session_start", arguments = new { project = "demo", mutationId = deniedMutation, task = "denied" }
            } })
        })
        {
            using var denied = await unlisted.PostAsync(endpoint,
                new StringContent(message, System.Text.Encoding.UTF8, "application/json"), ct);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var anonymous = await transport.PostAsync(endpoint,
                new StringContent(message, System.Text.Encoding.UTF8, "application/json"), ct);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Delete, HttpMethod.Options, HttpMethod.Head })
        {
            using var request = new HttpRequestMessage(method, endpoint);
            using var denied = await transport.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        }
        Assert.False(fixture.State.HasAdmission(deniedMutation));

        var mutation = Guid.NewGuid();
        var arguments = new Dictionary<string, object?> { ["mutationId"] = mutation, ["project"] = "demo", ["task"] = "fixture" };
        SessionStatus original;
        using (var firstHttp = fixture.Mcp.Connect(endpoint, "first"))
        await using (var first = await ConnectMcp(endpoint, firstHttp, ct))
        {
            var tools = await first.ListToolsAsync(cancellationToken: ct);
            Assert.Contains(tools, tool => tool.Name == "session_start");
            original = ReadMcpStatus(await first.CallToolAsync("session_start", arguments, cancellationToken: ct));
        }

        var lookup = new Dictionary<string, object?> { ["mutationId"] = mutation, ["project"] = "demo" };
        var status = new Dictionary<string, object?> { ["sessionId"] = original.SessionId };
        using var freshHttp = fixture.Mcp.Connect(endpoint, "first");
        await using var fresh = await ConnectMcp(endpoint, freshHttp, ct);
        Assert.Equal(original.SessionId, ReadMcpStatus(await fresh.CallToolAsync("session_lookup", lookup, cancellationToken: ct)).SessionId);
        Assert.Equal(original.Jobs.ToArray(),
            ReadMcpStatus(await fresh.CallToolAsync("session_status", status, cancellationToken: ct)).Jobs.ToArray());
        Assert.Equal(original.SessionId,
            ReadMcpStatus(await fresh.CallToolAsync("session_start", arguments, cancellationToken: ct)).SessionId);

        using var secondHttp = fixture.Mcp.Connect(endpoint, "second");
        await using var second = await ConnectMcp(endpoint, secondHttp, ct);
        Assert.True((await second.CallToolAsync("session_status", status, cancellationToken: ct)).IsError);

        fixture.Policy.SetPeople("second");
        Assert.Contains(await fresh.ListToolsAsync(cancellationToken: ct), tool => tool.Name == "session_start");
        Assert.True((await fresh.CallToolAsync("session_start", arguments, cancellationToken: ct)).IsError);
        Assert.True((await fresh.CallToolAsync("session_status", status, cancellationToken: ct)).IsError);
    }
    private static async Task AssertDenied(HttpClient client, StartSession request, string status, string lookup)
    {
        using var start = await client.PostAsJsonAsync(Sessions, request);
        using var read = await client.GetAsync(status);
        using var recovery = await client.GetAsync(lookup);
        Assert.All(new[] { start, read, recovery }, response =>
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
    }

}
