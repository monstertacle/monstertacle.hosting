using System.Text.Json.Serialization;

namespace Monstertacle.Hosting.Contracts;

public sealed record DelegateJob(Guid MutationId, [property: JsonRequired] int ExpectedRevision, string ParentSha256,
    string ChildLane, string Task);

public sealed record AcceptDelegatedJob(Guid MutationId, [property: JsonRequired] int ExpectedRevision,
    Guid ChildSessionId, string Sha256);

public sealed record JobDelegation(int Version, Guid ParentSessionId, Guid ParentJobId, string ParentSha256,
    int Revision, Guid? ChildSessionId = null, string? ChildLane = null, Guid? AdmissionMutationId = null,
    Guid? AcceptanceMutationId = null, string? AcceptedSha256 = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ContinuationMutationId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ContinuationSessionId = null);

public sealed record RegisterParentContinuation(Guid MutationId, [property: JsonRequired] int ExpectedRevision,
    string ParentSha256, Guid ChildSessionId, string ChildSha256);
