using Microsoft.Data.Sqlite;
using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.Security;
using Access = Monstertacle.Hosting.Security.BrokerPolicy.Access;

namespace Monstertacle.Hosting.ControlPlane;

internal sealed partial class SessionStore
{
    private static void AddDecisionSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var schema = Command(connection, transaction, """
            CREATE TABLE decision_events (
                sequence INTEGER PRIMARY KEY,
                event_id TEXT NOT NULL UNIQUE,
                parent_session TEXT NOT NULL REFERENCES sessions(id),
                parent_job TEXT NOT NULL REFERENCES jobs(id),
                child_session TEXT NOT NULL REFERENCES sessions(id),
                child_job TEXT NOT NULL UNIQUE REFERENCES jobs(id),
                principal TEXT NOT NULL, issuer TEXT NOT NULL, subject TEXT NOT NULL, project TEXT NOT NULL,
                parent_lane TEXT NOT NULL, child_lane TEXT NOT NULL, state TEXT NOT NULL, certainty TEXT NOT NULL
            ) STRICT;
            CREATE INDEX decision_page ON decision_events(principal, issuer, subject, project, parent_lane, child_lane, sequence);
            CREATE TRIGGER record_child_failure AFTER UPDATE OF state, execution_certainty ON jobs
            WHEN NEW.state IN ('failed', 'interrupted', 'timed-out')
                 AND NEW.worker_id IS NOT NULL AND NEW.fence IS NOT NULL
                 AND NEW.execution_certainty IN ('not-started', 'confirmed-ended')
                 AND (NEW.state IS NOT OLD.state OR NEW.execution_certainty IS NOT OLD.execution_certainty)
            BEGIN
                INSERT INTO decision_events(event_id, parent_session, parent_job, child_session, child_job,
                    principal, issuer, subject, project, parent_lane, child_lane, state, certainty)
                SELECT lower(hex(randomblob(16))), p.id, pj.id, c.id, NEW.id, c.principal, c.issuer, c.subject,
                       p.project, pj.lane, NEW.lane, NEW.state, NEW.execution_certainty
                FROM sessions c JOIN job_delegations d ON c.id=d.child_session AND c.delegated_from=d.parent_job
                JOIN jobs pj ON pj.id=d.parent_job JOIN sessions p ON p.id=pj.session_id
                JOIN job_results r ON r.job_id=pj.id AND r.digest=d.parent_sha256
                WHERE c.id=NEW.session_id AND d.acceptance_id IS NULL
                    AND d.principal=p.principal AND c.principal=p.principal
                    AND d.project=p.project AND c.project=p.project
                ON CONFLICT(child_job) DO NOTHING;
            END;
            PRAGMA user_version=8;
            """);
        schema.ExecuteNonQuery();
    }

    private static void VerifyDecisionSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var installed = Command(connection, transaction, """
            SELECT EXISTS (SELECT 1 FROM sqlite_schema WHERE type='trigger' AND name='record_child_failure' AND tbl_name='jobs')
               AND EXISTS (SELECT 1 FROM sqlite_schema WHERE type='table' AND name='decision_events');
            """);
        if ((long)installed.ExecuteScalar()! != 1)
            throw new InvalidDataException("The broker decision feed schema is incomplete.");
    }

    private const string DecisionScope = """
        FROM decision_events WHERE principal=$principal AND issuer=$issuer AND subject=$subject
            AND project=$project AND parent_lane=$parent AND child_lane=$child
        """;

    internal DecisionPage? Decisions(BrokerPolicy policy, Access caller, string project, string parentLane,
        string childLane, Guid? after)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction(deferred: true);
        var access = CurrentAccess(policy, caller);
        if (access is null || !access.CanReadDecisions(project, parentLane, childLane)) return null;

        (string Name, object Value)[] scope = [("$principal", access.Principal), ("$issuer", access.Identity.Issuer!),
            ("$subject", access.Identity.Subject!), ("$project", project), ("$parent", parentLane), ("$child", childLane)];
        long sequence = 0;
        if (after is { } cursor)
        {
            using var position = Command(connection, tx, "SELECT sequence " + DecisionScope + " AND event_id=$id;",
                [.. scope, ("$id", cursor.ToString("N"))]);
            if (position.ExecuteScalar() is not long value) return null;
            sequence = value;
        }

        using var page = Command(connection, tx, "SELECT event_id, parent_session, parent_job, child_session, child_job, state, certainty "
            + DecisionScope + " AND sequence > $sequence ORDER BY sequence LIMIT 32;", [.. scope, ("$sequence", sequence)]);
        using var row = page.ExecuteReader();
        var events = new List<ProjectDecision>();
        while (row.Read())
            events.Add(new(Guid.ParseExact(row.GetString(0), "N"), row.GetGuid(1), row.GetGuid(2), row.GetGuid(3),
                row.GetGuid(4), "child_failure_decision_required", row.GetString(5), row.GetString(6)));
        return new(1, project, parentLane, childLane, events, events.LastOrDefault()?.EventId ?? after);
    }
}
