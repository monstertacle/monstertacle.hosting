# Implementation plan for job delegation

The broker already binds sessions to an authenticated principal and distributes jobs through durable worker claims. Its ordinary start admits every project lane. A result acceptance verifies aggregate and artifact digests without recording a parent job. Implement the missing relationship within the existing SQLite transaction boundary.

Add optional ordered lane pairs to project policy, validated against registered distinct lanes, plus an explicit delegate action on the parent. Existing policies authorize no pairs. Continue to restrict workload actions to start/read. Require owner, current read/result/delegate on the parent lane and current read/start on the target for creation and dispatch. Acceptance additionally requires child read/result/accept-result. Use the private broker and public MCP entry points for the same decisions.

Upgrade the store atomically with a parent-job primary key, unique child reference and durable operation identities. Reuse normal admission, capacity checks, worker fence, provider execution and result verification. Keep separate mutation identities for ordinary and subordinate admissions. Return original mutation receipts on authorized identical retries, with a separate current-status read.

Use credential-free Release tests on .NET 11 with HTTPS, generated certificates, a disposable policy and real SQLite. Exercise stale/replayed requests, simultaneous contenders, grant revocation before dispatch and acceptance, integrity failure on retry, and broker restart. Observe a failing public entry point before implementation, then run the full suite, staged secret scan and tracked-source metrics. The feature needs no new dependency, private deployment or live provider.
