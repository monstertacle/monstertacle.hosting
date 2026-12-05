using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monstertacle.Hosting.ControlPlane;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;

namespace Monstertacle.Hosting.Tests;

internal sealed class BrokerHostFixture(string directory, FixturePolicy policy, FixtureState state,
    FixtureCertificates certificates, FixtureIssuer issuer)
{
    private WebApplication? app;
    public Uri Endpoint => new(app!.Urls.Single());

    public HttpClient Connect(string? token, bool useEdgeCertificate = true) =>
        certificates.Connect(Endpoint, token, useEdgeCertificate ? certificates.Edge : null);

    public HttpClient ConnectWorker(string lane, Func<HttpMessageHandler, HttpMessageHandler>? wrap = null) =>
        certificates.Connect(Endpoint, null, certificates.Workers[lane], wrap);

    public async Task<HttpClient> StartAsync(string subject)
    {
        var certificatePath = Path.Combine(directory, "server.pfx");
        File.WriteAllBytes(certificatePath, certificates.Server.Export(X509ContentType.Pfx));
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        var settings = new Dictionary<string, string?>
        {
            ["Broker:Authentication:Issuer"] = Issuer,
            ["Broker:Authentication:Audience"] = Audience,
            ["Broker:Authentication:Scope"] = Scope,
            ["Broker:Authentication:EdgeCertificateSha256"] = certificates.Edge.GetCertHashString(HashAlgorithmName.SHA256),
            ["Broker:DatabaseFile"] = state.DatabasePath,
            ["Broker:PolicyFile"] = policy.FilePath,
            ["Kestrel:Endpoints:Fixture:Url"] = "https://127.0.0.1:0",
            ["Kestrel:Certificates:Default:Path"] = certificatePath
        };
        foreach (var (lane, certificate) in certificates.Workers)
        {
            settings[$"Broker:Workers:{lane}:Lane"] = certificates.WorkerLane(lane);
            settings[$"Broker:Workers:{lane}:CertificateSha256"] = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        }

        if (issuer.WorkloadIssuer is { } workloadIssuer)
        {
            settings["Broker:Authentication:Workload:Issuer"] = workloadIssuer;
            settings["Broker:Authentication:Workload:Scope"] = WorkloadScope;
        }
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddSingleton<TimeProvider>(issuer.Clock);
        builder.Services.ConfigureAll<JwtBearerOptions>(
            options => options.BackchannelHttpHandler = issuer.Discovery(certificates));
        app = BrokerApplication.Build(builder);
        await app.StartAsync();
        return Connect(issuer.Token(subject));
    }

    public async Task StopAsync()
    {
        if (app is { } running)
        {
            app = null;
            await running.DisposeAsync();
        }
    }
}
