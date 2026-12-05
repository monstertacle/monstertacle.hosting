# Implementation plan

1. Preserve the existing child admission and acceptance contract. Add a scoped broker and MCP registration surface and an additive schema migration for a single mandate, with a second provenance pointer on admitted continuation sessions.
2. Use the existing writer transaction to verify the child receipt, both lanes, current authority and bounded queue admission. Keep prior immutable parent and child results separate from the new continuation session. Recheck binding before original-worker dispatch, including compatibility with older workers.
3. Reuse WorkerDispatch, WorkerLedger and SessionRuntime. Submit the new fence into the retained parent runtime session after verifying the original request evidence. An absent parent is a terminal not-started observation. Record output through normal result custody.
4. Qualify through real broker HTTP, the authentication boundary, restored SQLite state and a real Multisession worker; retain the unregistered acceptance regression from 020. Keep site configuration and real credentials outside the checkout.
