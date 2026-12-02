using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;

namespace Monstertacle.Hosting.Tests;

internal sealed class FixtureIssuer : IDisposable
{
    private readonly RSA signing = RSA.Create(2048);
    private readonly DiscoveryClock clock = new();
    private int keyRequests;

    public TimeProvider Clock => clock;
    public string MetadataIssuer { get; set; } = Issuer;
    public string? WorkloadIssuer { get; set; }
    public bool UseInvalidSigningKey { get; set; }
    public int KeyRequests => Volatile.Read(ref keyRequests);

    public void AdvanceClock() => clock.Advance();

    public void Dispose() => signing.Dispose();

    public HttpClientHandler Discovery(FixtureCertificates certificates) => new DiscoveryHandler(this, certificates);

    public string Token(string subject, string issuer = Issuer, string audience = Audience, string scope = Scope,
        bool expired = false, SecurityKey? signingKey = null, string algorithm = SecurityAlgorithms.RsaSha256)
    {
        signingKey ??= new RsaSecurityKey(signing);
        signingKey.KeyId = "fixture";
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(issuer, audience, [new Claim("sub", subject), new Claim("scope", scope)],
            now.AddMinutes(-10), now.AddMinutes(expired ? -1 : 10), new SigningCredentials(signingKey, algorithm));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class DiscoveryClock : TimeProvider
    {
        private long extraMinutes;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddMinutes(Interlocked.Read(ref extraMinutes));
        public void Advance() => Interlocked.Add(ref extraMinutes, 6);
    }

    private sealed class DiscoveryHandler : HttpClientHandler
    {
        private readonly FixtureIssuer fixture;

        public DiscoveryHandler(FixtureIssuer fixture, FixtureCertificates certificates)
        {
            this.fixture = fixture;
            AllowAutoRedirect = false;
            certificates.Pin(this);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (fixture.WorkloadIssuer is { } issuer &&
                request.RequestUri?.GetLeftPart(UriPartial.Authority) == issuer)
            {
                return base.SendAsync(request, cancellationToken);
            }

            if (request.RequestUri?.AbsoluteUri == Issuer + "/.well-known/openid-configuration")
            {
                return Reply(new { issuer = fixture.MetadataIssuer, jwks_uri = Issuer + "/jwks" });
            }

            Assert.Equal(Issuer + "/jwks", request.RequestUri?.AbsoluteUri);
            Interlocked.Increment(ref fixture.keyRequests);
            var key = fixture.signing.ExportParameters(false);
            return Reply(new
            {
                keys = new[] { new
                {
                    kty = "RSA", kid = "fixture", use = "sig", alg = "RS256",
                    n = fixture.UseInvalidSigningKey ? "AQ" : Base64UrlEncoder.Encode(key.Modulus),
                    e = Base64UrlEncoder.Encode(key.Exponent)
                } }
            });
        }

        private static Task<HttpResponseMessage> Reply<T>(T content) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(content) });
    }
}
