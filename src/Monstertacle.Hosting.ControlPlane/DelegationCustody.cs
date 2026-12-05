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
            ALTER TABLE sessions ADD COLUMN delegated_from TEXT REFERENCES jobs(id);
            CREATE UNIQUE INDEX sessions_by_handover ON sessions(delegated_from) WHERE delegated_from IS NOT NULL;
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

    private sealed record Handover(string Project, string Lane, JobDelegation State, string? TaskDigest, string? OutputDigest);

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
        var output = result.Manifest.Artifacts switch { [] => Sha256([]), [{ Name: "output" } file] => file.Sha256, _ => null };
        var state = new JobDelegation(1, sessionId, jobId, result.Sha256, 0);
        using var query = Command(connection, tx, """
            WITH child(id) AS (
                SELECT child_session FROM job_delegations WHERE parent_job = $job
                UNION SELECT id FROM sessions WHERE delegated_from = $job
            )
            SELECT s.id, j.lane, d.admission_id, d.acceptance_id, d.accepted_sha256, s.payload_digest, d.parent_sha256,
                   d.parent_job, s.delegated_from, m.mutation_id, m.followup_session,
                   (SELECT id FROM sessions WHERE continued_from = d.parent_job),
                   s.principal = d.principal AND s.principal = $principal AND s.project = d.project AND s.project = $project,
                   d.continuation_mutation
            FROM child LEFT JOIN job_delegations d ON d.child_session = child.id
            LEFT JOIN sessions s ON s.id = child.id LEFT JOIN jobs j ON j.session_id = s.id
            LEFT JOIN job_continuations m ON m.parent_job = d.parent_job;
            """, ("$job", jobId.ToString("D")), ("$principal", access.Principal), ("$project", parent.Project));
        using var row = query.ExecuteReader();
        if (!row.Read()) return new(parent.Project, job.Lane, state, null, output);
        if (row.IsDBNull(7) || row.IsDBNull(8) || row.IsDBNull(1) ||
            row.GetString(7) != jobId.ToString("D") || row.GetString(7) != row.GetString(8))
            throw new InvalidDataException("The child session and its delegation disagree on their parent.");
        VerifyContinuationLinks(row);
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
            AcceptedSha256 = row.IsDBNull(4) ? null : row.GetString(4),
            ContinuationMutationId = row.IsDBNull(9) ? null : Guid.Parse(row.GetString(9)),
            ContinuationSessionId = row.IsDBNull(10) ? null : Guid.Parse(row.GetString(10))
        }, row.GetString(5), output);
    }

    private static void VerifyContinuationLinks(SqliteDataReader row)
    {
        bool mutationMatches = Equals(row.GetValue(9), row.GetValue(13));
        bool sessionMatches = Equals(row.GetValue(10), row.GetValue(11));
        bool acceptedWithFollowup = row.IsDBNull(9) || row.IsDBNull(3) == row.IsDBNull(10);
        if (!row.GetBoolean(12) || !mutationMatches || !sessionMatches || !acceptedWithFollowup)
            throw new InvalidDataException("The stored handover and its child or continuation disagree.");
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
                   acceptedChildren = (project.Delegations ?? []).Where(pair => pair.Parent == lane &&
                       access.CanContinue(project.Id, lane, pair.Child) && access.Allows(project.Id, [pair.Child], "accept-result"))
                       .Select(pair => pair.Child).ToArray(),
                   parents = (project.Delegations ?? []).Where(pair => pair.Child == lane &&
                       access.CanDelegate(project.Id, pair.Parent, lane)).Select(pair => pair.Parent).ToArray() };
    }

    private static bool CanDispatchDelegation(SqliteConnection connection, SqliteTransaction tx, Access access,
        string project, Guid childSession, string childLane)
    {
        using var origin = Command(connection, tx, """
            SELECT s.delegated_from, d.parent_job, j.session_id FROM sessions s
            LEFT JOIN job_delegations d ON d.child_session = s.id
            LEFT JOIN jobs j ON j.id = d.parent_job WHERE s.id = $child;
            """, ("$child", childSession.ToString("D")));
        Guid parentSession;
        Guid parentJob;
        using (var row = origin.ExecuteReader())
        {
            if (!row.Read()) return false;
            if (row.IsDBNull(0) && row.IsDBNull(1)) return true;
            if (row.IsDBNull(0) || row.IsDBNull(1) || row.IsDBNull(2) || row.GetString(0) != row.GetString(1))
                return false;
            parentSession = Guid.Parse(row.GetString(2));
            parentJob = Guid.Parse(row.GetString(1));
        }
        var handover = ReadHandover(connection, tx, access, parentSession, parentJob);
        return handover?.Project == project && handover.State.ChildLane == childLane &&
            handover.State.ChildSessionId == childSession;
    }
}
