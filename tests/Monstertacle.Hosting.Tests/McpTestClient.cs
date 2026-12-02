using System.Net.Http.Json;
using System.Text.Json;
using ModelContextProtocol.Client;
using Monstertacle.Hosting.Contracts;

namespace Monstertacle.Hosting.Tests;

internal static class McpTestClient
{
    public static Task<McpClient> ConnectMcp(Uri endpoint, HttpClient client, CancellationToken cancellationToken) =>
        McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint,
            TransportMode = HttpTransportMode.StreamableHttp
        }, client), cancellationToken: cancellationToken);

    public static async Task<HttpResponseMessage> SendMcp(HttpClient client, Uri endpoint, string method, object parameters,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method, @params = parameters })
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", "2025-11-25");
        return await client.SendAsync(request, cancellationToken);
    }

    public static SessionStatus ReadMcpStatus(ModelContextProtocol.Protocol.CallToolResult result) =>
        ReadMcp<SessionStatus>(result);

    public static T ReadMcp<T>(ModelContextProtocol.Protocol.CallToolResult result)
    {
        Assert.NotEqual(true, result.IsError);
        return Assert.IsType<JsonElement>(result.StructuredContent)
            .Deserialize<T>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }
}
