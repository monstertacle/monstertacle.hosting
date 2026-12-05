using System.ComponentModel;
using ModelContextProtocol.Server;
using Monstertacle.Hosting.Contracts;

namespace Monstertacle.Hosting.McpHost;

internal sealed class DelegationTools
{
    private static string Route(Guid sessionId, Guid jobId) =>
        $"{SessionContract.Route}/{sessionId:D}/jobs/{jobId:D}/delegation";

    [McpServerTool(Name = "job_delegation", UseStructuredContent = true, ReadOnly = true)]
    [Description("Inspect an owned, confirmed parent handover, its revision and any child disposition.")]
    public static Task<JobDelegation> Status(Guid sessionId, Guid jobId, BrokerSessionClient broker, CancellationToken cancellationToken) =>
        broker.Send<JobDelegation>(HttpMethod.Get, Route(sessionId, jobId), null, cancellationToken);

    [McpServerTool(Name = "job_delegate", UseStructuredContent = true)]
    [Description("Admit one child job on an enrolled destination lane for an exact parent handover. Retain the mutation ID.")]
    public static Task<JobDelegation> Delegate(Guid sessionId, Guid jobId, DelegateJob request, BrokerSessionClient broker,
        CancellationToken cancellationToken) =>
        broker.Send<JobDelegation>(HttpMethod.Post, Route(sessionId, jobId), request, cancellationToken);

    [McpServerTool(Name = "job_register_parent_continuation", UseStructuredContent = true)]
    [Description("Register one fixed acknowledgement in the original hosted parent session before accepting an exact child result.")]
    public static Task<JobDelegation> Register(Guid sessionId, Guid jobId, RegisterParentContinuation request, BrokerSessionClient broker,
        CancellationToken cancellationToken) =>
        broker.Send<JobDelegation>(HttpMethod.Post, Route(sessionId, jobId) + "/continuation", request, cancellationToken);

    [McpServerTool(Name = "job_accept_child", UseStructuredContent = true)]
    [Description("Accept a verified child result at the pending parent revision using the exact digest and a stable mutation ID.")]
    public static Task<JobDelegation> Accept(Guid sessionId, Guid jobId, AcceptDelegatedJob request, BrokerSessionClient broker,
        CancellationToken cancellationToken) =>
        broker.Send<JobDelegation>(HttpMethod.Post, Route(sessionId, jobId) + "/accept", request, cancellationToken);
}
