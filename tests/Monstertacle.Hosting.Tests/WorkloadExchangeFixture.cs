using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using Monstertacle.Hosting.Security;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;

namespace Monstertacle.Hosting.Tests;

internal sealed class WorkloadExchangeFixture(FixtureCertificates certificates, FixtureIssuer issuer, FixturePolicy policy)
{
    public async Task<LoopbackTokenExchange> StartAsync(
        Func<CancellationToken, Task<IEnumerable<SecurityKey>>> githubKeys, GitHubWorkloadTrust? trust = null)
    {
        trust ??= new GitHubWorkloadTrust(AssertionAudience, new("1234567", TrustedWorkflow, "refs/heads/main", "push", "trusted"));
        var exchange = new LoopbackTokenExchange(trust, githubKeys, certificates.Server, Audience, WorkloadScope, WorkloadSubject);
        await exchange.StartAsync();
        issuer.WorkloadIssuer = exchange.Issuer;
        return exchange;
    }

    public async Task<(int Exit, JsonElement Body)> RunToolAsync(string[] args, Uri endpoint, Uri tokenEndpoint, string assertion)
    {
        var settings = new Dictionary<string, string>
        {
            ["HOSTING_PROJECT"] = "demo", ["HOSTING_MCP_URL"] = Audience,
            ["HOSTING_TOKEN_URL"] = tokenEndpoint.AbsoluteUri, ["HOSTING_SCOPE"] = WorkloadScope,
            ["HOSTING_ASSERTION_AUDIENCE"] = AssertionAudience,
            ["ACTIONS_ID_TOKEN_REQUEST_URL"] = "https://pipelines.actions.githubusercontent.com/fixture?api-version=1",
            ["ACTIONS_ID_TOKEN_REQUEST_TOKEN"] = "fixture-request-token"
        };
        using var output = new StringWriter();
        var exit = await Tool.Program.RunAsync(args, settings.GetValueOrDefault, output, new ToolHandler(certificates.Server, assertion, endpoint));
        using var document = JsonDocument.Parse(output.ToString());
        return (exit, document.RootElement.Clone());
    }

    public void SetPolicy(DateTimeOffset? expiresUtc) => policy.Write(JsonSerializer.Serialize(new
    {
        version = 1,
        projects = new[] { new { id = "demo", lanes = new[] { "primary" } }, new { id = "other", lanes = new[] { "primary" } } },
        people = new[] { new { id = WorkloadSubject, identities = new[] { new { issuer = Issuer, subject = WorkloadSubject } }, grants = Array.Empty<object>() } },
        workload = expiresUtc is null ? null : new
        {
            id = WorkloadSubject, identity = new { issuer = issuer.WorkloadIssuer, subject = WorkloadSubject },
            expiresUtc, project = "demo", grants = new[] { new { project = "demo", lane = "primary", actions = new[] { "start", "read" } } }
        }
    }));

    public static async Task<HttpResponseMessage> Exchange(HttpClient http, Uri endpoint, string assertion, string resource = Audience)
    {
        using var request = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = LoopbackTokenExchange.GrantType,
            ["subject_token_type"] = LoopbackTokenExchange.JwtType,
            ["requested_token_type"] = LoopbackTokenExchange.AccessTokenType,
            ["resource"] = resource, ["scope"] = WorkloadScope, ["subject_token"] = assertion
        });
        return await http.PostAsync(endpoint, request);
    }

    private sealed class ToolHandler : HttpClientHandler
    {
        private readonly string assertion;
        private readonly Uri endpoint;

        public ToolHandler(X509Certificate2 server, string assertion, Uri endpoint)
        {
            this.assertion = assertion;
            this.endpoint = endpoint;
            AllowAutoRedirect = false;
            UseCookies = false;
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) => server.Equals(certificate);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host == "pipelines.actions.githubusercontent.com")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("?api-version=1&audience=urn%3Ahosting%3Afixture", request.RequestUri.Query);
                Assert.Equal("fixture-request-token", request.Headers.Authorization?.Parameter);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { value = assertion })
                });
            }

            Assert.NotEqual(assertion, request.Headers.Authorization?.Parameter);
            if (request.RequestUri?.AbsoluteUri == Audience)
            {
                request.RequestUri = endpoint;
            }
            return base.SendAsync(request, cancellationToken);
        }
    }

    public static string Assertion(RSA signing, GitHubAssertionFixtureClaims? workflow = null,
        string issuer = GitHubWorkloadTrust.Issuer, string audience = AssertionAudience, bool expired = false)
    {
        workflow ??= new();
        var claims = new List<Claim>
        {
            new("sub", WorkloadSubject), new("workflow_ref", workflow.Workflow), new("repository_id", workflow.Repository),
            new("ref", workflow.Branch), new("event_name", workflow.EventName), new("environment", workflow.Environment)
        };
        if (workflow.JobWorkflow is not null)
        {
            claims.Add(new Claim("job_workflow_ref", workflow.JobWorkflow));
        }

        var now = DateTime.UtcNow;
        var key = new RsaSecurityKey(signing) { KeyId = "github" };
        var assertion = new JwtSecurityToken(issuer, audience, claims, now.AddMinutes(-2), now.AddMinutes(expired ? -1 : 2),
            new SigningCredentials(key, SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(assertion);
    }
}
