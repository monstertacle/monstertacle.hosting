using Monstertacle.Hosting.Security;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Monstertacle.Hosting.Contracts;
using Access = Monstertacle.Hosting.Security.BrokerPolicy.Access;
using Worker = Monstertacle.Hosting.ControlPlane.WorkerRegistrations.WorkerIdentity;

namespace Monstertacle.Hosting.ControlPlane;

internal sealed partial class SessionStore
{
    private const string WorkerProjection = """
        SELECT j.id, j.session_id, j.fence, j.lane, j.state, j.cancel_requested,
               s.project, s.task, s.principal, s.issuer, s.subject, j.execution_certainty, j.cancel_unsupported, s.continued_from, c.parent_job, c.parent_fence, c.child_session, c.child_sha256, c.parent_output
        FROM jobs j JOIN sessions s ON s.id = j.session_id
        LEFT JOIN job_continuations c ON c.followup_session = s.id
        """;

    public JobClaim? Claim(Worker worker, Guid mutation, BrokerPolicy policy, bool canContinue = false)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var existing = ReadWorkerJob(connection, transaction, """
             WHERE j.worker_id = $worker AND j.lane = $lane AND j.claim_mutation = $mutation;
            """, ("$worker", worker.Id), ("$lane", worker.Lane), ("$mutation", mutation.ToString("D")));
        if (existing is not null)
        {
            return existing.Claim.Parent is null || canContinue ? existing.Claim : null;
        }

        var current = policy.Read();
        if (current is null)
        {
            return null;
        }

        var grants = ClaimGrants(policy, current, worker.Lane);
        using var candidate = Command(connection, transaction, """
            SELECT j.id
            FROM jobs j JOIN sessions s ON s.id = j.session_id
            LEFT JOIN job_continuations c ON c.followup_session = s.id
            LEFT JOIN job_delegations d ON d.child_session = s.id
            LEFT JOIN jobs parent ON parent.id = d.parent_job
            LEFT JOIN job_delegations owner ON owner.parent_job = c.parent_job
            LEFT JOIN jobs source ON source.id = c.parent_job
            LEFT JOIN jobs delegated ON delegated.session_id = owner.child_session
            WHERE j.lane = $lane AND j.state = 'queued' AND j.cancel_requested = 0
              AND EXISTS (
                SELECT 1 FROM json_each($grants) g
                WHERE g.value ->> 'person' = s.principal AND g.value ->> 'project' = s.project
                  AND g.value ->> 'issuer' = s.issuer AND g.value ->> 'subject' = s.subject
                  AND ((s.continued_from IS NULL AND c.parent_job IS NULL) OR
                       ($capable AND s.continued_from = c.parent_job AND c.parent_worker = $worker AND source.worker_id = $worker
                        AND source.fence = c.parent_fence AND source.lane = j.lane AND c.parent_lane = j.lane
                        AND c.child_lane = delegated.lane AND owner.accepted_sha256 = c.child_sha256
                        AND c.child_session = owner.child_session AND delegated.lane IN (SELECT value FROM json_each(g.value, '$.acceptedChildren'))))
                  AND ((d.parent_job IS NULL AND s.delegated_from IS NULL) OR
                       (d.parent_job = s.delegated_from AND parent.lane IN (SELECT value FROM json_each(g.value, '$.parents'))))
              )
            ORDER BY s.admitted_utc, j.id LIMIT 1;
            """, ("$lane", worker.Lane), ("$grants", JsonSerializer.Serialize(grants)), ("$capable", canContinue), ("$worker", worker.Id));
        Guid jobId;
        using (var row = candidate.ExecuteReader())
        {
            if (!row.Read())
            {
                return null;
            }

            jobId = Guid.ParseExact(row.GetString(0), "D");
        }

        var fence = Guid.NewGuid();
        using var claim = Command(connection, transaction, """
            UPDATE jobs SET state = 'claimed', worker_id = $worker, claim_mutation = $mutation, fence = $fence
            WHERE id = $id;
            """, ("$worker", worker.Id), ("$mutation", mutation.ToString("D")), ("$fence", fence.ToString("D")),
            ("$id", jobId.ToString("D")));
        claim.ExecuteNonQuery();
        var claimed = FindClaim(connection, transaction, worker, jobId, fence)!.Claim;
        transaction.Commit();
        return claimed;
    }

    public JobClaim? Observe(Worker worker, Guid jobId, Guid fence)
    {
        using var connection = Open();
        return FindClaim(connection, null, worker, jobId, fence)?.Claim;
    }

    public DispatchDecision AuthorizeDispatch(Worker worker, Guid jobId, Guid fence, BrokerPolicy policy, bool canContinue = false)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var job = FindClaim(connection, transaction, worker, jobId, fence);
        if (job is null)
        {
            return new(DispatchOutcome.Missing);
        }

        var access = policy.Resolve(job.Identity);
        if (access is null || access.Principal != job.Principal || !access.Allows(job.Project, [worker.Lane], "start") ||
            !CanDispatchDelegation(connection, transaction, access, job.Project, job.Claim.SessionId, worker.Lane) ||
            !CanDispatchContinuation(connection, transaction, access, job, worker, canContinue))
        {
            return new(DispatchOutcome.Denied);
        }

        if (job.Claim.CancellationRequested || job.Claim.State is not ("claimed" or "dispatch-authorized"))
        {
            return new(DispatchOutcome.Unavailable);
        }

        if (job.Claim.State == "claimed")
        {
            using var dispatch = Command(connection, transaction, """
                UPDATE jobs SET state = 'dispatch-authorized' WHERE id = $id;
                """, ("$id", jobId.ToString("D")));
            dispatch.ExecuteNonQuery();
        }

        transaction.Commit();
        return new(DispatchOutcome.Authorized,
            new(job.Claim with { State = "dispatch-authorized" }, job.Project, job.Task));
    }

    public Cancellation Cancel(Access access, Guid sessionId, Guid mutation)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var session = FindOwnedSession(connection, transaction, access, sessionId);
        if (!CanCancel(access, session))
        {
            return new(CancelOutcome.Missing);
        }

        using var receipt = Command(connection, transaction, """
            SELECT session_id FROM cancellations
            WHERE principal = $principal AND project = $project AND mutation_id = $mutation;
            """, ("$principal", access.Principal), ("$project", session!.Project), ("$mutation", mutation.ToString("D")));
        if (receipt.ExecuteScalar() is string target)
        {
            if (target == sessionId.ToString("D"))
            {
                return new(CancelOutcome.Accepted, ProjectStatus(session));
            }

            return CanCancel(access, FindOwnedSession(connection, transaction, access, Guid.ParseExact(target, "D")))
                ? new(CancelOutcome.Conflict)
                : new(CancelOutcome.Missing);
        }

        using var cancel = Command(connection, transaction, """
            INSERT INTO cancellations (session_id, principal, project, mutation_id)
            VALUES ($id, $principal, $project, $mutation);
            UPDATE jobs
            SET state = CASE WHEN state IN ('queued', 'claimed') THEN 'cancelled' ELSE state END,
                cancel_requested = 1
            WHERE session_id = $id AND (state IN ('queued', 'claimed', 'dispatch-authorized', 'running')
                OR execution_certainty = 'unknown');
            """, ("$id", sessionId.ToString("D")), ("$principal", access.Principal), ("$project", session.Project),
            ("$mutation", mutation.ToString("D")));
        cancel.ExecuteNonQuery();
        var updated = FindOwnedSession(connection, transaction, access, sessionId)!;
        transaction.Commit();
        return new(CancelOutcome.Accepted, ProjectStatus(updated));
    }

    private static bool CanCancel(Access access, Entry? entry) =>
        entry is not null && CanRead(access, entry) &&
        access.Allows(entry.Project, entry.Jobs.Select(job => job.Lane).ToArray(), "cancel");

    private static Entry? FindOwnedSession(SqliteConnection connection, SqliteTransaction? transaction, Access access, Guid id) =>
        ReadRows(connection, transaction, Projection + " WHERE s.principal = $principal AND s.id = $id ORDER BY j.ordinal;",
            ("$principal", access.Principal), ("$id", id.ToString("D"))).SingleOrDefault();

    private static WorkerJob? FindClaim(SqliteConnection connection, SqliteTransaction? transaction, Worker worker,
        Guid jobId, Guid fence) =>
        ReadWorkerJob(connection, transaction, """
             WHERE j.worker_id = $worker AND j.lane = $lane AND j.id = $id AND j.fence = $fence;
            """, ("$worker", worker.Id), ("$lane", worker.Lane), ("$id", jobId.ToString("D")), ("$fence", fence.ToString("D")));

    private static WorkerJob? ReadWorkerJob(SqliteConnection connection, SqliteTransaction? transaction, string where,
        params (string Name, object Value)[] parameters)
    {
        using var command = Command(connection, transaction, WorkerProjection + where, parameters);
        using var row = command.ExecuteReader();
        if (!row.Read())
        {
            return null;
        }

        if (row.IsDBNull(13) != row.IsDBNull(14) || !row.IsDBNull(13) && row.GetString(13) != row.GetString(14))
            throw new InvalidDataException("The continuation session lacks a matching mandate.");
        ParentBinding? parent = row.IsDBNull(13) ? null : new(Guid.Parse(row.GetString(13)), Guid.Parse(row.GetString(15)),
            Guid.Parse(row.GetString(16)), row.GetString(17), row.GetString(18));
        var claim = new JobClaim(Guid.ParseExact(row.GetString(0), "D"), Guid.ParseExact(row.GetString(1), "D"),
            Guid.ParseExact(row.GetString(2), "D"), row.GetString(3), row.GetString(4), row.GetBoolean(5), parent);
        return new(claim, row.GetString(6), row.GetString(7), row.GetString(8), new(row.GetString(9), row.GetString(10)),
            row.IsDBNull(11) ? null : row.GetString(11), row.GetBoolean(12));
    }

    public ObservationOutcome RecordObservation(Worker worker, Guid jobId, Guid fence, JobObservation observation)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var job = FindClaim(connection, transaction, worker, jobId, fence);
        if (job is null)
        {
            return ObservationOutcome.Missing;
        }

        if (HasSameEvidence(job, observation))
        {
            return ObservationOutcome.Accepted;
        }

        if (!CanRecordEvidence(job, observation))
        {
            return ObservationOutcome.Conflict;
        }

        UpdateEvidence(connection, transaction, jobId, observation);
        transaction.Commit();
        return ObservationOutcome.Accepted;
    }

    private static bool HasSameEvidence(WorkerJob job, JobObservation observation) =>
        job.Claim.State == observation.State && job.Certainty == observation.Certainty &&
        job.CancellationUnsupported == observation.CancellationUnsupported;

    private static bool CanRecordEvidence(WorkerJob job, JobObservation observation)
    {
        var refinesUncertainty = job.Certainty == "unknown" && observation.Certainty == "confirmed-ended" &&
            job.Claim.State == observation.State;
        return (job.Claim.State is "dispatch-authorized" or "running" || refinesUncertainty) &&
            (job.Claim.State != "running" || observation.Certainty != "not-started") &&
            (!observation.CancellationUnsupported || job.Claim.CancellationRequested) &&
            (!job.CancellationUnsupported || observation.CancellationUnsupported);
    }

    private static void UpdateEvidence(SqliteConnection connection, SqliteTransaction transaction, Guid jobId,
        JobObservation observation)
    {
        using var update = Command(connection, transaction, """
            UPDATE jobs SET state = $state, execution_certainty = $certainty, cancel_unsupported = $unsupported
            WHERE id = $id;
            """, ("$state", observation.State), ("$certainty", observation.Certainty),
            ("$unsupported", observation.CancellationUnsupported), ("$id", jobId.ToString("D")));
        update.ExecuteNonQuery();
    }

    private sealed record WorkerJob(JobClaim Claim, string Project, string Task, string Principal,
        BrokerPolicy.Identity Identity, string? Certainty, bool CancellationUnsupported);
    public sealed record DispatchDecision(DispatchOutcome Outcome, JobDispatch? Dispatch = null);
    public enum DispatchOutcome { Authorized, Missing, Denied, Unavailable }
    public sealed record Cancellation(CancelOutcome Outcome, SessionStatus? Session = null);
    public enum CancelOutcome { Accepted, Conflict, Missing }
    public enum ObservationOutcome { Accepted, Conflict, Missing }
}
