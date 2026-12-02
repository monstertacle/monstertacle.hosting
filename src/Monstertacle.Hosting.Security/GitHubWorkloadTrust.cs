using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Monstertacle.Hosting.Security;

internal sealed class GitHubWorkloadTrust
{
    public const string Issuer = "https://token.actions.githubusercontent.com";

    private readonly JsonWebTokenHandler handler = new() { MaximumTokenSizeInBytes = 16 * 1024 };
    private readonly string audience;
    private readonly GitHubWorkflowIdentity workflow;

    public GitHubWorkloadTrust(string audience, GitHubWorkflowIdentity workflow)
    {
        if (string.IsNullOrWhiteSpace(audience) ||
            string.IsNullOrEmpty(workflow.RepositoryId) || !workflow.RepositoryId.All(char.IsAsciiDigit) ||
            !workflow.BranchRef.StartsWith("refs/heads/", StringComparison.Ordinal) ||
            workflow.BranchRef.Length <= "refs/heads/".Length ||
            !workflow.WorkflowRef.Contains("/.github/workflows/", StringComparison.Ordinal) ||
            !workflow.WorkflowRef.EndsWith("@" + workflow.BranchRef, StringComparison.Ordinal) ||
            workflow.EventName is not ("push" or "workflow_dispatch") ||
            (workflow.Environment is not null && string.IsNullOrWhiteSpace(workflow.Environment)) ||
            (workflow.JobWorkflowRef is not null && !workflow.JobWorkflowRef.Contains("/.github/workflows/", StringComparison.Ordinal)))
        {
            throw new ArgumentException("GitHub workload trust requires an explicit repository, workflow, branch, audience and trusted event.");
        }

        this.audience = audience;
        this.workflow = workflow;
    }

    public async Task<bool> AcceptsAsync(string assertion, IEnumerable<SecurityKey> issuerKeys)
    {
        var result = await handler.ValidateTokenAsync(assertion, new TokenValidationParameters
        {
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = issuerKeys,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateIssuer = true,
            IssuerValidator = (value, _, _) => value == Issuer ? value : throw new SecurityTokenInvalidIssuerException(),
            ValidateAudience = true,
            AudienceValidator = (values, _, _) => values?.Take(2).ToArray() is [var value] && value == audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.Zero
        });
        if (!result.IsValid || result.ClaimsIdentity is not { } claims)
        {
            return false;
        }

        return Matches(claims, "repository_id", workflow.RepositoryId) &&
               Matches(claims, "workflow_ref", workflow.WorkflowRef) &&
               Matches(claims, "ref", workflow.BranchRef) &&
               Matches(claims, "event_name", workflow.EventName) &&
               Matches(claims, "environment", workflow.Environment) &&
               (workflow.JobWorkflowRef is { } reusable
                   ? Matches(claims, "job_workflow_ref", reusable)
                   : Matches(claims, "job_workflow_ref", null) || Matches(claims, "job_workflow_ref", workflow.WorkflowRef));
    }

    private static bool Matches(ClaimsIdentity claims, string type, string? expected) =>
        claims.FindAll(type).Take(2).ToArray() switch
        {
            [] => expected is null,
            [{ Value: var value }] => expected is not null && value == expected,
            _ => false
        };
}
