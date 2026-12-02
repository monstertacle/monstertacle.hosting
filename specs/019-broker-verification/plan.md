# Implementation plan

**Branch** `019-broker-verification` | [Specification](spec.md)

## Technical approach

Use .NET 11 and the existing xUnit HTTPS fixtures. Organize tests by human authentication, workload federation, session recovery, worker coordination and result custody. Keep certificate and token issuance, broker and MCP lifecycle, fixture policy, and database inspection with the corresponding fixture owners. The workload fixture builds GitHub assertions from separate workflow claim and transport/signature settings. Preserve ephemeral origins, pinned certificates, revocation paths and lost-response simulations.

Review how the broker makes the authenticated worker available to endpoints. Keep any change local to the authenticated worker handoff, with the certificate gate still preceding authorization and endpoint binding. Validate both directions of caller/worker isolation through the real broker entry point.

Compare the exact source trees with the same Codemetr 0.5.0 invocation and run Release tests under the workspace memory cap. Verify discovery with the workflow's filter and run the synthetic federation and exchange scenarios locally. Keep authentic GitHub issuance bound to the existing protected main workload.

## Constitution review

The existing public .NET 11 dependencies, contract versions and durable-state semantics apply. Authentication stays separate from execution and policy stays fail-closed. Local verification uses only generated credentials at disposable endpoints. Review the exact staged changes for site details and run the required staged secret scanner.
