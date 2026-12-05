namespace Monstertacle.Hosting.Contracts;

public sealed record ProjectDecision(Guid EventId, Guid ParentSessionId, Guid ParentJobId, Guid ChildSessionId,
    Guid ChildJobId, string Reason, string State, string Certainty);

public sealed record DecisionPage(int Version, string Project, string ParentLane, string ChildLane,
    IReadOnlyList<ProjectDecision> Events, Guid? NextCursor);
