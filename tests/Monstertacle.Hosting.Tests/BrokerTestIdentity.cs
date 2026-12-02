using Monstertacle.Hosting.Contracts;

namespace Monstertacle.Hosting.Tests;

internal static class BrokerTestIdentity
{
    public const string Sessions = SessionContract.Route;
    public const string Issuer = "https://identity.example";
    public const string Audience = "https://hosting.example/mcp";
    public const string Scope = "sessions";
    public const string WorkloadScope = "ci-sessions";
    public const string WorkloadSubject = "fixture-ci";
    public const string AssertionAudience = "urn:hosting:fixture";
    public const string TrustedWorkflow = "example/hosting/.github/workflows/trusted.yml@refs/heads/main";
}
