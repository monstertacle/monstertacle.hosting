namespace Monstertacle.Hosting.Security;

internal sealed record GitHubWorkflowIdentity(
    string RepositoryId,
    string WorkflowRef,
    string BranchRef,
    string EventName,
    string? Environment = null,
    string? JobWorkflowRef = null);
