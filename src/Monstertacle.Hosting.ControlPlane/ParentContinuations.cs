using Microsoft.Data.Sqlite;
using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.Security;
using Access = Monstertacle.Hosting.Security.BrokerPolicy.Access;

namespace Monstertacle.Hosting.ControlPlane;

internal sealed partial class SessionStore
{
    private static void AddContinuationSchema(SqliteConnection connection, SqliteTransaction tx)
    {
        using var schema = Command(connection, tx, """
            ALTER TABLE job_delegations ADD COLUMN continuation_mutation TEXT;
            ALTER TABLE sessions ADD COLUMN continued_from TEXT REFERENCES jobs(id);
            CREATE UNIQUE INDEX sessions_by_continuation ON sessions(continued_from) WHERE continued_from IS NOT NULL;
            CREATE TABLE job_continuations (
              parent_job TEXT PRIMARY KEY REFERENCES job_delegations(parent_job),
              parent_sha256 TEXT NOT NULL, child_session TEXT NOT NULL REFERENCES sessions(id), child_sha256 TEXT NOT NULL,
              principal TEXT NOT NULL, project TEXT NOT NULL, issuer TEXT NOT NULL, subject TEXT NOT NULL,
              parent_worker TEXT NOT NULL, parent_fence TEXT NOT NULL, parent_output TEXT NOT NULL, mutation_id TEXT NOT NULL,
              parent_lane TEXT NOT NULL, child_lane TEXT NOT NULL,
              followup_session TEXT UNIQUE REFERENCES sessions(id), UNIQUE(principal, project, mutation_id)
            ) STRICT;
            PRAGMA user_version = 7;
            """);
        schema.ExecuteNonQuery();
    }

    private sealed record Mandate(Guid Id, string ParentDigest, Guid Child, string Digest, string Principal, string Project,
        string Issuer, string Subject, string Worker, Guid Fence, Guid? Followup, string ParentOutput, string ParentLane, string ChildLane)
    {
        internal bool Matches(Access access, Handover handover) => Principal == access.Principal && Project == handover.Project &&
            Issuer == access.Identity.Issuer && Subject == access.Identity.Subject && Child == handover.State.ChildSessionId &&
            ParentDigest == handover.State.ParentSha256 && ParentOutput == handover.OutputDigest &&
            ParentLane == handover.Lane && ChildLane == handover.State.ChildLane;

        internal string Acknowledgement => ParentBinding.Instruction(Child, Digest);
    }

    private static Mandate? ReadMandate(SqliteConnection connection, SqliteTransaction tx, Guid parentJob)
    {
        using var query = Command(connection, tx, """
            SELECT mutation_id, parent_sha256, child_session, child_sha256, principal, project, issuer, subject,
                   parent_worker, parent_fence, followup_session, parent_output, parent_lane, child_lane
            FROM job_continuations WHERE parent_job = $job;
            """, ("$job", parentJob.ToString("D")));
        using var row = query.ExecuteReader();
        return row.Read() ? new(Guid.Parse(row.GetString(0)), row.GetString(1), Guid.Parse(row.GetString(2)),
            row.GetString(3), row.GetString(4), row.GetString(5), row.GetString(6), row.GetString(7),
            row.GetString(8), Guid.Parse(row.GetString(9)), row.IsDBNull(10) ? null : Guid.Parse(row.GetString(10)), row.GetString(11), row.GetString(12), row.GetString(13)) : null;
    }

    internal Disposition RegisterContinuation(BrokerPolicy policy, Access caller, Guid sessionId, Guid jobId,
        RegisterParentContinuation request)
    {
        if (request.MutationId == Guid.Empty || request.ChildSessionId == Guid.Empty ||
            !ValidDigest(request.ParentSha256) || !ValidDigest(request.ChildSha256)) return new(DispositionOutcome.Invalid);
        using var connection = Open();
        using var tx = connection.BeginTransaction(deferred: false);
        if (CurrentAccess(policy, caller) is not { } access ||
            ReadHandover(connection, tx, access, sessionId, jobId) is not { State.ChildLane: { } child } handover ||
            !access.CanContinue(handover.Project, handover.Lane, child)) return new(DispositionOutcome.Missing);
        if (request.ExpectedRevision != 1 || handover.OutputDigest is null || request.ParentSha256 != handover.State.ParentSha256 ||
            request.ChildSessionId != handover.State.ChildSessionId ||
            FindOwnedSession(connection, tx, access, request.ChildSessionId) is not { } childSession ||
            !VerifiedChild(connection, tx, childSession, request.ChildSha256)) return new(DispositionOutcome.Conflict);

        if (ReadMandate(connection, tx, jobId) is { } existing)
        {
            if (!existing.Matches(access, handover) || existing.Id != request.MutationId ||
                existing.Digest != request.ChildSha256) return new(DispositionOutcome.Conflict);
            return new(DispositionOutcome.Ok, handover.State with { Revision = 1, AcceptanceMutationId = null,
                AcceptedSha256 = null, ContinuationSessionId = null });
        }
        if (handover.State.Revision != 1 || MutationUsed(connection, tx, access.Principal, handover.Project, request.MutationId))
            return new(DispositionOutcome.Conflict);
        using var register = Command(connection, tx, """
            INSERT INTO job_continuations (parent_job,parent_sha256,child_session,child_sha256,principal,project,issuer,subject,
                                           parent_worker,parent_fence,parent_output,mutation_id,parent_lane,child_lane)
            SELECT j.id,$parent,$child,$digest,s.principal,s.project,s.issuer,s.subject,j.worker_id,j.fence,$output,$mutation,j.lane,$childlane
            FROM jobs j JOIN sessions s ON s.id=j.session_id
            WHERE j.id=$job AND s.issuer=$issuer AND s.subject=$subject AND j.worker_id IS NOT NULL AND j.fence IS NOT NULL
              AND s.continued_from IS NULL AND NOT EXISTS (SELECT 1 FROM job_continuations m WHERE m.followup_session=s.id);
            """, ("$childlane", child), ("$output", handover.OutputDigest), ("$parent", request.ParentSha256), ("$child", request.ChildSessionId.ToString("D")), ("$digest", request.ChildSha256),
            ("$mutation", request.MutationId.ToString("D")), ("$job", jobId.ToString("D")),
            ("$issuer", access.Identity.Issuer!), ("$subject", access.Identity.Subject!));
        if (register.ExecuteNonQuery() != 1) return new(DispositionOutcome.Conflict);
        using var pin = Command(connection, tx, "UPDATE job_delegations SET continuation_mutation=$mutation WHERE parent_job=$job;",
            ("$mutation", request.MutationId.ToString("D")), ("$job", jobId.ToString("D")));
        pin.ExecuteNonQuery();
        tx.Commit();
        return new(DispositionOutcome.Ok, handover.State with { ContinuationMutationId = request.MutationId });
    }

    private Disposition ActivateContinuation(SqliteConnection connection, SqliteTransaction tx, Access access,
        Handover handover, AcceptDelegatedJob acceptance)
    {
        var state = handover.State;
        if (ReadMandate(connection, tx, state.ParentJobId) is not { } mandate) return new(DispositionOutcome.Ok, state);
        if (!mandate.Matches(access, handover) || !access.CanContinue(handover.Project, handover.Lane, state.ChildLane!))
            return new(DispositionOutcome.Missing);
        if (mandate.Digest != acceptance.Sha256 || mandate.Followup is not null ||
            OriginalParent(connection, tx, state.ParentJobId, handover.Lane, mandate) != state.ParentSessionId)
            return new(DispositionOutcome.Conflict);
        var task = new StartSession(Guid.NewGuid(), handover.Project, mandate.Acknowledgement);
        var session = Admit(connection, tx, access, task, task.GetPayloadDigest(), [handover.Lane]).Session;
        if (session is null) return new(DispositionOutcome.Capacity);
        using var link = Command(connection, tx, """
            UPDATE sessions SET continued_from=$job WHERE id=$session;
            UPDATE job_continuations SET followup_session=$session WHERE parent_job=$job;
            """, ("$job", state.ParentJobId.ToString("D")), ("$session", session.SessionId.ToString("D")));
        link.ExecuteNonQuery();
        return new(DispositionOutcome.Ok, state with { ContinuationSessionId = session.SessionId });
    }
}
