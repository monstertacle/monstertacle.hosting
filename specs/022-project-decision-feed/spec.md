# Project decision feed

A human controller needs to learn that a delegated child can no longer produce an acceptable success. Today the controller must already know the child ID and poll its status. The broker owns the worker claim, the child session and its original parent.

## Observable contract

- Offer a read-only HTTPS and MCP page for one project and ordered parent/child lane pair. Require current human identity, original child-admitting principal and issuer/subject, an enrolled route, and explicit decision-feed and read grants on both lanes. A read-only operator profile can receive these grants. Recheck them on each invocation. An identity with an identical lane grant sees only its own originally delegated work, including a parent admitted by an alias of the same principal.
- Capture only the first post-upgrade, worker-confirmed unsuccessful transition of an unaccepted delegated child. Eligible states are failed, interrupted or timed-out with confirmed-ended or not-started evidence. The event means that normal success acceptance cannot proceed and the owner may investigate. Return the observed state and certainty verbatim. Missing or unknown evidence, successful completion, ordinary sessions and cancellation intent alone create no such obligation. A subsequent confirmed failure still qualifies.
- Commit a single stable event together with the fenced worker observation or completion. Replays produce no duplicate. Use an opaque event cursor scoped to the caller, project and lane pair. An empty page preserves its input cursor. Reject a cursor outside its source scope. Reading a page makes no decision and transfers no task, result, artifact or credentials.
- No historical query or notification delivery is performed during upgrade. A later refinement from unknown to confirmed-ended qualifies at the time of the new observation. Consumers persist their own last processed cursor.

## Historical source correspondence

| Historical source | What this release can attest |
| --- | --- |
| agent.waiting, child_failure_decision_required | A delegated Hosting child's own confirmed unsuccessful observation. The old externally authored waiting phase, its delivery decisions and arbitrary agents are outside this source. |
| agent.work_status, agent.assignment_status | Existing owned session/job status offers a snapshot. There is no equivalent work or assignment event stream. |
| agent.run_started, agent.run_ended | Worker dispatch and observation support owned-job status. They confer no historical actor or native execution identity. |
| subagent.changed | The existing delegation and optional original-parent continuation expose individual dispositions. No general subagent lifecycle producer is enrolled here. |
| milestone.completed, artifact.published | Historical publisher-authored events remain archival. A result artifact or child receipt supplies no publication mandate. |

## Acceptance

Use a synthetic authenticated HTTPS owner and registered worker. Admit a child on a real parent, observe failure, verify the page, replay the completion and read the cursor after restart. Remove the route or a grant and require denial of the next page. Check other subjects/projects and unrelated workers. Verify a successful child, uncertain evidence or a pre-existing terminal row does not create an event by itself.
