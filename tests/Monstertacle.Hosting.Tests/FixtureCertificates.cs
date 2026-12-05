using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Monstertacle.Hosting.Tests;

internal sealed class FixtureCertificates : IDisposable
{
    private readonly Dictionary<string, X509Certificate2> workers = new(StringComparer.Ordinal);
    public X509Certificate2 Server { get; } = CreateCertificate("server", "1.3.6.1.5.5.7.3.1");
    public X509Certificate2 Edge { get; } = CreateCertificate("edge", "1.3.6.1.5.5.7.3.2");
    public IReadOnlyDictionary<string, X509Certificate2> Workers => workers;

    private readonly Dictionary<string, string> workerLanes = new(StringComparer.Ordinal);
    public string WorkerLane(string id) => workerLanes[id];

    public void RegisterWorker(string id, string? lane = null)
    {
        workers.Add(id, CreateCertificate(id, "1.3.6.1.5.5.7.3.2"));
        workerLanes.Add(id, lane ?? id);
    }

    public void Pin(HttpClientHandler handler) =>
        handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) => Server.Equals(certificate);

    public void Dispose()
    {
        Edge.Dispose();
        foreach (var certificate in workers.Values)
        {
            certificate.Dispose();
        }
        Server.Dispose();
    }

    public HttpClient Connect(Uri endpoint, string? token, X509Certificate2? certificate = null,
        Func<HttpMessageHandler, HttpMessageHandler>? wrap = null)
    {
        var handler = new HttpClientHandler();
        Pin(handler);
        if (certificate is not null)
        {
            handler.ClientCertificates.Add(certificate);
        }

        var client = new HttpClient(wrap?.Invoke(handler) ?? handler) { BaseAddress = endpoint, Timeout = TimeSpan.FromSeconds(15) };
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private static X509Certificate2 CreateCertificate(string name, string usage)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new(usage) }, false));
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var pfx = generated.Export(X509ContentType.Pfx);
        try
        {
            // Schannel needs the client private key to be accessible through the Windows key store.
            return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }
}
