using Microsoft.Data.Sqlite;
using Access = Monstertacle.Hosting.Security.BrokerPolicy.Access;
using Worker = Monstertacle.Hosting.ControlPlane.WorkerRegistrations.WorkerIdentity;

namespace Monstertacle.Hosting.ControlPlane;

internal sealed partial class SessionStore
{
    private static Guid? OriginalParent(SqliteConnection connection, SqliteTransaction tx, Guid parentJob,
        string lane, Mandate mandate)
    {
        using var origin = Command(connection, tx, """
            SELECT s.id FROM jobs j JOIN sessions s ON s.id=j.session_id
            WHERE j.id=$job AND j.worker_id=$worker AND j.fence=$fence AND j.lane=$lane
              AND s.principal=$principal AND s.project=$project AND s.issuer=$issuer AND s.subject=$subject
              AND s.continued_from IS NULL AND NOT EXISTS (SELECT 1 FROM job_continuations m WHERE m.followup_session=s.id);
            """, ("$job", parentJob.ToString("D")), ("$worker", mandate.Worker), ("$fence", mandate.Fence.ToString("D")),
            ("$lane", lane), ("$principal", mandate.Principal), ("$project", mandate.Project),
            ("$issuer", mandate.Issuer), ("$subject", mandate.Subject));
        return origin.ExecuteScalar() is string id ? Guid.Parse(id) : null;
    }

    private static bool CanDispatchContinuation(SqliteConnection connection, SqliteTransaction tx, Access access,
        WorkerJob job, Worker worker, bool capable)
    {
        if (job.Claim.Parent is not { } parent) return true;
        if (!capable || ReadMandate(connection, tx, parent.JobId) is not { } mandate ||
            mandate.Followup != job.Claim.SessionId || mandate.Worker != worker.Id || mandate.Fence != parent.Fence ||
            mandate.Project != job.Project || mandate.Acknowledgement != job.Task ||
            OriginalParent(connection, tx, parent.JobId, worker.Lane, mandate) is not { } original) return false;
        var handover = ReadHandover(connection, tx, access, original, parent.JobId);
        return handover is { State: { Revision: 2, ChildLane: { } child } } && mandate.Matches(access, handover) &&
            handover.State.AcceptedSha256 == mandate.Digest && access.CanContinue(job.Project, worker.Lane, child) &&
            access.Allows(job.Project, [child], "accept-result") &&
            FindOwnedSession(connection, tx, access, mandate.Child) is { } childSession &&
            VerifiedChild(connection, tx, childSession, mandate.Digest);
    }
}
