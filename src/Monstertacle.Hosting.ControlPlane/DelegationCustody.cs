using Microsoft.Data.Sqlite;
using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.Security;
using Access = Monstertacle.Hosting.Security.BrokerPolicy.Access;

namespace Monstertacle.Hosting.ControlPlane;

internal sealed partial class SessionStore
{
    private static void AddDelegationSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var schema = Command(connection, transaction, """
            CREATE TABLE job_delegations (
                parent_job TEXT PRIMARY KEY REFERENCES jobs(id),
                parent_sha256 TEXT NOT NULL,
                child_session TEXT NOT NULL UNIQUE REFERENCES sessions(id),
                principal TEXT NOT NULL,
                project TEXT NOT NULL,
                admission_id TEXT NOT NULL,
                acceptance_id TEXT,
                accepted_sha256 TEXT,
                UNIQUE (principal, project, admission_id),
                UNIQUE (principal, project, acceptance_id),
                CHECK ((acceptance_id IS NULL) = (accepted_sha256 IS NULL))
            ) STRICT;
            PRAGMA user_version = 6;
            """);
        schema.ExecuteNonQuery();
    }

    private sealed record Handover(string Project, string Lane, JobDelegation State, string? TaskDigest);

    private static Handover? ReadHandover(SqliteConnection connection, SqliteTransaction tx, Access access,
        Guid sessionId, Guid jobId)
    {
        var parent = FindOwnedSession(connection, tx, access, sessionId);
        var job = parent?.Jobs.SingleOrDefault(item => item.JobId == jobId);
        if (parent is null || job is null || !access.CanCoordinate(parent.Project, job.Lane))
            return null;

        var result = ReadJobResult(connection, tx, sessionId, jobId);
        if (result?.Manifest.Evidence is not { State: "succeeded", Certainty: "confirmed-ended" })
            return null;

        CheckArtifacts(connection, tx, result.Manifest);
        var state = new JobDelegation(1, sessionId, jobId, result.Sha256, 0);
        using var query = Command(connection, tx, """
            SELECT d.child_session, j.lane, d.admission_id, d.acceptance_id, d.accepted_sha256, s.payload_digest, d.parent_sha256
            FROM job_delegations d JOIN sessions s ON s.id = d.child_session
            JOIN jobs j ON j.session_id = s.id WHERE d.parent_job = $job;
            """, ("$job", jobId.ToString("D")));
        using var row = query.ExecuteReader();
        if (!row.Read()) return new(parent.Project, job.Lane, state, null);
        var childLane = row.GetString(1);
        if (!access.CanDelegate(parent.Project, job.Lane, childLane)) return null;
        if (row.GetString(6) != result.Sha256)
            throw new InvalidDataException("The stored parent handover no longer matches its delegation.");
        return new(parent.Project, job.Lane, state with
        {
            Revision = row.IsDBNull(3) ? 1 : 2,
            ChildSessionId = Guid.Parse(row.GetString(0)), ChildLane = childLane,
            AdmissionMutationId = Guid.Parse(row.GetString(2)),
            AcceptanceMutationId = row.IsDBNull(3) ? null : Guid.Parse(row.GetString(3)),
            AcceptedSha256 = row.IsDBNull(4) ? null : row.GetString(4)
        }, row.GetString(5));
    }

    private static void CheckArtifacts(SqliteConnection connection, SqliteTransaction tx, JobResultManifest manifest)
    {
        foreach (var artifact in manifest.Artifacts)
            _ = ReadVerifiedBytes(connection, tx, manifest.JobId, artifact);
    }

    private static IEnumerable<object> ClaimGrants(BrokerPolicy policy, BrokerPolicy.Policy current, string lane)
    {
        var projects = current.Projects.ToDictionary(project => project.Id, StringComparer.Ordinal);
        return from person in policy.Claimants(current)
               from grant in person.Grants
               where grant.Lane == lane && grant.Actions.Contains("start", StringComparer.Ordinal)
               let project = projects[grant.Project]
               from identity in person.Identities
               let access = new Access(person, identity, current.Projects)
               select new { person = person.Id, project = project.Id, issuer = identity.Issuer, subject = identity.Subject,
                   parents = (project.Delegations ?? []).Where(pair => pair.Child == lane &&
                       access.CanDelegate(project.Id, pair.Parent, lane)).Select(pair => pair.Parent).ToArray() };
    }

    private static bool CanDispatchDelegation(SqliteConnection connection, SqliteTransaction tx, Access access,
        string project, Guid childSession, string childLane)
    {
        using var origin = Command(connection, tx, """
            SELECT j.session_id, j.id FROM job_delegations d JOIN jobs j ON j.id = d.parent_job
            WHERE d.child_session = $child;
            """, ("$child", childSession.ToString("D")));
        Guid parentSession;
        Guid parentJob;
        using (var row = origin.ExecuteReader())
        {
            if (!row.Read()) return true;
            parentSession = Guid.Parse(row.GetString(0));
            parentJob = Guid.Parse(row.GetString(1));
        }
        var handover = ReadHandover(connection, tx, access, parentSession, parentJob);
        return handover?.Project == project && handover.State.ChildLane == childLane &&
            handover.State.ChildSessionId == childSession;
    }
}
