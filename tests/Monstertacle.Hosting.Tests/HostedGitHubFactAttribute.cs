namespace Monstertacle.Hosting.Tests;

internal sealed class HostedGitHubFactAttribute : FactAttribute
{
    public HostedGitHubFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("HOSTING_RUN_GITHUB_OIDC_SMOKE") != "1")
        {
            Skip = "Requires the repository's main-only hosted OIDC workflow.";
        }
    }
}
