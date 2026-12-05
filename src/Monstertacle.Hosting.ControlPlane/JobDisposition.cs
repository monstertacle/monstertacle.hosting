using Microsoft.Data.Sqlite;
using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.Security;
using Access = Monstertacle.Hosting.Security.BrokerPolicy.Access;

namespace Monstertacle.Hosting.ControlPlane;

internal sealed partial class SessionStore
{
    internal sealed record Disposition(DispositionOutcome Outcome, JobDelegation? State = null);
    internal enum DispositionOutcome { Ok, Missing, Conflict, Invalid, Capacity }

    internal JobDelegation? Delegation(BrokerPolicy policy, Access caller, Guid sessionId, Guid jobId)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction(deferred: true);
        if (CurrentAccess(policy, caller) is not { } access) return null;
        var handover = ReadHandover(connection, tx, access, sessionId, jobId);
        if (handover?.State is { Revision: 2, ChildLane: { } child } &&
            (!access.Allows(handover.Project, [child], "result") || !access.Allows(handover.Project, [child], "accept-result")))
            return null;
        if (handover?.State is { ContinuationMutationId: not null, ChildLane: { } source } &&
            !access.CanContinue(handover.Project, handover.Lane, source))
            return handover.State with { ContinuationMutationId = null, ContinuationSessionId = null };
        return handover?.State;
    }

    internal Disposition Delegate(BrokerPolicy policy, Access caller, Guid sessionId, Guid jobId, DelegateJob request)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction(deferred: false);
        if (CurrentAccess(policy, caller) is not { } access) return new(DispositionOutcome.Missing);
        var handover = ReadHandover(connection, tx, access, sessionId, jobId);
        if (handover is null || !access.CanDelegate(handover.Project, handover.Lane, request.ChildLane))
            return new(DispositionOutcome.Missing);

        var child = new StartSession(Guid.NewGuid(), handover.Project, request.Task);
        if (!child.IsValid() || request.MutationId == Guid.Empty || !ValidDigest(request.ParentSha256))
            return new(DispositionOutcome.Invalid);

        var digest = child.GetPayloadDigest();
        var state = handover.State;
        if (request.ExpectedRevision != 0 || state.ParentSha256 != request.ParentSha256)
            return new(DispositionOutcome.Conflict);
        if (state.ChildSessionId is not null)
        {
            if (state.AdmissionMutationId != request.MutationId || state.ChildLane != request.ChildLane ||
                digest != handover.TaskDigest) return new(DispositionOutcome.Conflict);
            return new(DispositionOutcome.Ok, state with { Revision = 1, AcceptanceMutationId = null, AcceptedSha256 = null, ContinuationMutationId = null, ContinuationSessionId = null });
        }

        if (MutationUsed(connection, tx, access.Principal, handover.Project, request.MutationId))
            return new(DispositionOutcome.Conflict);
        var admission = Admit(connection, tx, access, child, digest, [request.ChildLane]);
        if (admission.Session is not { } admitted) return new(DispositionOutcome.Capacity);
        using var link = Command(connection, tx, """
            UPDATE sessions SET delegated_from = $job WHERE id = $child;
            INSERT INTO job_delegations (parent_job, parent_sha256, child_session, principal, project, admission_id)
            VALUES ($job, $handover, $child, $principal, $project, $mutation);
            """, ("$job", jobId.ToString("D")), ("$child", admitted.SessionId.ToString("D")),
            ("$principal", access.Principal), ("$project", handover.Project), ("$mutation", request.MutationId.ToString("D")),
            ("$handover", state.ParentSha256));
        link.ExecuteNonQuery();
        tx.Commit();
        return new(DispositionOutcome.Ok, state with { Revision = 1, ChildSessionId = admitted.SessionId,
            ChildLane = request.ChildLane, AdmissionMutationId = request.MutationId });
    }

    internal Disposition AcceptDelegation(BrokerPolicy policy, Access caller, Guid sessionId, Guid jobId, AcceptDelegatedJob request)
    {
        if (request.ChildSessionId == Guid.Empty || request.MutationId == Guid.Empty || !ValidDigest(request.Sha256))
            return new(DispositionOutcome.Invalid);
        using var connection = Open();
        using var tx = connection.BeginTransaction(deferred: false);
        if (CurrentAccess(policy, caller) is not { } access) return new(DispositionOutcome.Missing);
        var handover = ReadHandover(connection, tx, access, sessionId, jobId);
        if (handover is null) return new(DispositionOutcome.Missing);
        var state = handover.State;
        if (request.ExpectedRevision != 1 || state.ChildSessionId != request.ChildSessionId)
            return new(DispositionOutcome.Conflict);
        var child = FindOwnedSession(connection, tx, access, request.ChildSessionId);
        if (!AllowsAll(access, child, "result") || !AllowsAll(access, child, "accept-result"))
            return new(DispositionOutcome.Missing);
        if (!VerifiedChild(connection, tx, child!, request.Sha256)) return new(DispositionOutcome.Conflict);
        if (ReadMandate(connection, tx, jobId) is { } mandate &&
            (!mandate.Matches(access, handover) || !access.CanContinue(handover.Project, handover.Lane, state.ChildLane!)))
            return new(DispositionOutcome.Missing);
        if (state.AcceptanceMutationId is { } existing)
            return existing == request.MutationId && state.AcceptedSha256 == request.Sha256
                ? new(DispositionOutcome.Ok, state) : new(DispositionOutcome.Conflict);

        if (MutationUsed(connection, tx, access.Principal, handover.Project, request.MutationId))
            return new(DispositionOutcome.Conflict);
        var continuation = ActivateContinuation(connection, tx, access, handover, request);
        if (continuation.State is not { } accepted) return continuation;
        using var update = Command(connection, tx, """
            UPDATE job_delegations SET acceptance_id = $mutation, accepted_sha256 = $digest WHERE parent_job = $job;
            """, ("$mutation", request.MutationId.ToString("D")), ("$digest", request.Sha256), ("$job", jobId.ToString("D")));
        update.ExecuteNonQuery();
        tx.Commit();
        return new(DispositionOutcome.Ok, accepted with { Revision = 2, AcceptanceMutationId = request.MutationId,
            AcceptedSha256 = request.Sha256 });
    }

    private static Access? CurrentAccess(BrokerPolicy policy, Access caller)
    {
        var current = policy.Resolve(caller.Identity);
        return current?.Principal == caller.Principal ? current : null;
    }

    private static bool MutationUsed(SqliteConnection connection, SqliteTransaction tx, string principal,
        string project, Guid mutation)
    {
        using var existing = Command(connection, tx, """
            SELECT 1 FROM job_delegations WHERE principal = $principal AND project = $project
              AND (admission_id = $mutation OR acceptance_id = $mutation)
            UNION ALL SELECT 1 FROM job_continuations WHERE principal = $principal AND project = $project AND mutation_id = $mutation LIMIT 1;
            """, ("$principal", principal), ("$project", project), ("$mutation", mutation.ToString("D")));
        return existing.ExecuteScalar() is not null;
    }

    private static bool VerifiedChild(SqliteConnection connection, SqliteTransaction tx, Entry child, string digest)
    {
        var result = BuildAggregate(connection, tx, child);
        if (result.Sha256 != digest || !result.Manifest.Complete ||
            result.Manifest.Jobs.Single().Result?.Manifest is not { Evidence: { State: "succeeded", Certainty: "confirmed-ended" } } manifest)
            return false;
        CheckArtifacts(connection, tx, manifest);
        return true;
    }

    private static bool ValidDigest(string? value) => value is { Length: 64 } &&
        value.All(character => char.IsAsciiDigit(character) || character is >= 'a' and <= 'f');
}
