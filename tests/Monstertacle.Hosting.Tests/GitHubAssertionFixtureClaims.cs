using static Monstertacle.Hosting.Tests.BrokerTestIdentity;

namespace Monstertacle.Hosting.Tests;

internal sealed record GitHubAssertionFixtureClaims(
    string Workflow = TrustedWorkflow,
    string Repository = "1234567",
    string Branch = "refs/heads/main",
    string EventName = "push",
    string Environment = "trusted",
    string? JobWorkflow = null);
