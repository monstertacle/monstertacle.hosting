using System.Text.Json.Serialization;

namespace Monstertacle.Hosting.Contracts;

public static class WorkerContract
{
    public const string Route = "/v1/worker";
    public const string ContinuationHeader = "X-Monstertacle-Parent-Continuation";
}

public sealed record ClaimJob(Guid MutationId);

public sealed record ParentBinding(Guid JobId, Guid Fence, Guid ChildSessionId, string ChildSha256, string ParentOutputSha256)
{
    public static string Instruction(Guid child, string digest) => $"Acknowledge the accepted child result {child:D} with SHA-256 {digest}.";
    [JsonIgnore] public string Acknowledgement => Instruction(ChildSessionId, ChildSha256);
}

public sealed record JobClaim(Guid JobId, Guid SessionId, Guid Fence, string Lane, string State, bool CancellationRequested,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    ParentBinding? Parent = null);

public sealed record JobDispatch(JobClaim Claim, string Project, string Task);

public sealed record CancelSession(Guid MutationId);

public sealed record JobObservation(string State, string Certainty, bool CancellationUnsupported = false)
{
    public bool IsValid() => (State, Certainty) switch
    {
        ("running", "in-progress") => true,
        ("succeeded", "confirmed-ended") => true,
        ("failed" or "interrupted" or "timed-out" or "cancelled",
            "not-started" or "confirmed-ended" or "unknown") => true,
        _ => false
    };
}
