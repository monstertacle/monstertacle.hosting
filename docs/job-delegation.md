# Delegate a confirmed parent handover

A registered project can allow an owner to send one follow-up to a specific worker lane. The broker binds that decision to a parent job and its successful result. A child receives the task supplied by the authorized owner and runs through the existing worker queue. The parent stays at its original execution outcome.

## Configure the route

Add the following project entry to the policy used by the edge and the broker. Keep updates atomic at each deployment. Existing policies omit `delegations` and grant no delegation routes.

```json
{
  "id": "review",
  "lanes": ["author", "reviewer"],
  "delegations": [{"parent": "author", "child": "reviewer"}]
}
```

Grant the owning human principal `delegate`, `read` and `result` on the parent lane and `start` and `read` on the child lane. Grant `result` and `accept-result` on the child lane for acceptance. Ordinary session admission still requires its normal grants on every planned lane. Workload identities retain their restricted actions. Read grants and separate enrollment alone cannot create a child. The broker resolves current authority again after obtaining its write transaction. Removing a route stops new admissions, previously queued claims and future dispatch authorizations. Work already authorized can have external effects. Use the existing cancellation and execution-evidence operations to investigate it.

## Submit, recover and accept

1. Call MCP `job_delegation` with `sessionId` and `jobId` for the originating job. For a confirmed successful parent the response includes `parentSha256` and `revision`. An available handover has revision 0. Store those values with the parent identities.
2. Call `job_delegate` with the same IDs and a `request` containing a fresh `mutationId`, `expectedRevision`, `parentSha256`, `childLane` and `task`. Save the receipt with its `childSessionId` and revision 1. Only one child is admitted for this handover. The child session contains one job in the selected lane. After a lost response, repeat the identical mutation or use `job_delegation` to read current state.
3. Inspect the child's `session_status`, `session_result` and any permitted `session_artifact`. To accept a complete, successful, confirmed-ended child result, call `job_accept_child` with the parent IDs and a `request` containing a fresh `mutationId`, `expectedRevision` 1, the exact `childSessionId` and the aggregate `sha256`. The returned revision 2 records the accepting mutation and digest. The broker checks all retained child artifact bytes again on retry. A failed, cancelled or uncertain child remains available for investigation.
4. A retry of the original admission returns its original revision-1 receipt after acceptance. Read the parent's current disposition separately. The existing `session_accept_result` records a different decision and leaves the parent disposition unchanged.

The matching authenticated broker path is `/v1/sessions/{sessionId}/jobs/{jobId}/delegation`. GET reads the handover, POST admits the child, and POST to the `/accept` suffix accepts it. The POST body contains the request fields directly. A stale revision or conflicting payload returns HTTP 409. An unavailable or unauthorized handover returns HTTP 404. Mutation identifiers for the delegation are scoped to the owning principal and project. The broker upgrades earlier databases transactionally to version 8. Preserve an operator-controlled backup for reinstating an older binary.

## Register one acknowledgement in the hosted parent session

Once the child has a confirmed successful result and the handover is still at revision 1, the owner can call MCP `job_register_parent_continuation` or POST to the delegation's `/continuation` path. Register the exact `parentSha256`, `childSessionId`, `childSha256`, `expectedRevision` 1 and a new stable `mutationId`. Grant the original owner `continue-parent` and `start` on the parent lane and `result` on the child lane for this option. Child acceptance separately requires `accept-result`. The current grants, registered route, originating identity and retained artifact bytes govern acceptance and dispatch. A previously authorized request can already be in progress when a grant is withdrawn.

Registration fixes one instruction that acknowledges the child's identifier and digest. The broker supplies only these verified identifiers as input. On explicit `job_accept_child`, the receipt includes a new `continuationSessionId`. Read that session's normal status and result to determine whether the acknowledgement executed. An acceptance receipt alone confirms admission. Repeat an identical mutation after a lost response. An accepted handover without a prior mandate keeps its original disposition.

Only the original, continuation-capable worker may claim the new job. It uses its own retained Multisession parent session and a new request fence, including after a restart. Missing original request evidence produces `failed` / `not-started`. The owner's provider determines what conversation context it preserves. This operation grants no access to an external native client or desktop thread.

Read the [project decision feed](project-decisions.md) for newly observed unsuccessful children on an enrolled route.
