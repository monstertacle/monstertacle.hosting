using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Monstertacle.Hosting.McpHost;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;

namespace Monstertacle.Hosting.Tests;

internal sealed class McpHostFixture(string directory, FixturePolicy policy, BrokerHostFixture broker,
    FixtureCertificates certificates, FixtureIssuer issuer)
{
    public async Task<WebApplication> StartAsync(bool publicIngress = false, bool sharedPolicy = false)
    {
        var edgePolicy = sharedPolicy ? policy.FilePath : Path.Combine(directory, "edge-policy.json");
        var edgeCertificate = Path.Combine(directory, "edge.pfx");
        if (!sharedPolicy)
        {
            File.Copy(policy.FilePath, edgePolicy, overwrite: true);
        }
        File.WriteAllBytes(edgeCertificate, certificates.Edge.Export(X509ContentType.Pfx));
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mcp:Authentication:Issuer"] = Issuer,
            ["Mcp:Authentication:Audience"] = Audience,
            ["Mcp:Authentication:Scope"] = Scope,
            ["Mcp:PublicIngress:Enabled"] = publicIngress.ToString(),
            ["Mcp:PublicIngress:Hostname"] = new Uri(Audience).Host,
            ["Mcp:PolicyFile"] = edgePolicy,
            ["Mcp:BrokerUrl"] = broker.Endpoint.OriginalString,
            ["Mcp:BrokerClientCertificateFile"] = edgeCertificate,
            ["Kestrel:Endpoints:Fixture:Url"] = "https://127.0.0.1:0",
            ["Kestrel:Certificates:Default:Path"] = Path.Combine(directory, "server.pfx")
        });
        if (issuer.WorkloadIssuer is { } workloadIssuer)
        {
            builder.Configuration["Mcp:Authentication:Workload:Issuer"] = workloadIssuer;
            builder.Configuration["Mcp:Authentication:Workload:Scope"] = WorkloadScope;
        }
        builder.Services.ConfigureAll<JwtBearerOptions>(
            options => options.BackchannelHttpHandler = issuer.Discovery(certificates));
        builder.Services.PostConfigure<HttpClientFactoryOptions>(McpApplication.BrokerClientName,
            options => options.HttpMessageHandlerBuilderActions.Add(handler =>
                certificates.Pin((HttpClientHandler)handler.PrimaryHandler)));
        var host = McpApplication.Build(builder);
        try
        {
            await host.StartAsync();
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    public HttpClient Connect(Uri endpoint, string? subject = null) =>
        certificates.Connect(endpoint, subject is null ? null : issuer.Token(subject));

    public HttpClient ConnectToken(Uri endpoint, string? token) => certificates.Connect(endpoint, token);
}
