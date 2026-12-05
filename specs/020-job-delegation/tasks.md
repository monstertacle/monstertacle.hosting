# Job delegation tasks

- [x] Record the owning service, user scenarios, authority and acceptance conditions.
- [x] Reproduce the missing public operation with an HTTPS regression.
- [x] Add validated route policy, broker contracts, migration, atomic admission and result disposition.
- [x] Expose the operations through MCP and document their usage.
- [x] Qualify concurrent and revoked callers, restart, verified bytes, current and replayed receipts, and complete the repository gates.

## Local acceptance

Before implementation the HTTPS handover read returned 404 for a verified parent. With the new contract, the .NET 11 Release suite passed 49 tests, including 11 delegation scenarios. One existing GitHub-issued OIDC case is restricted to its hosted workflow. A local repetition briefly lost an unrelated loopback MCP connection in the workload test. Three consecutive full reruns passed. The pinned tool package packed and restored from a disposable feed.

The ordinary Codemetr 0.5.0 guard covered 79 tracked C# files and 136 types with zero numeric violations, skipped files or parse errors. Compiler captures for all 16 changed C# files covered every S/O/L/I/D input with zero compilation errors, review findings or violations. The broader static scan flags an existing inactive platform branch in WorkerRuntime. The full compiler-context analysis includes all 79 authored files and flags one generated regular-expression partial outside the authored inventory. Native CI qualifies both supported platforms separately.

Review added a current-policy check inside the writer transaction. The 2 additional tests hold an independent SQLite writer, revoke the pair while the mutation is waiting, and verify that both child admission and acceptance retain the previous revision. The Windows matrix on the initial candidate found a pooled handle retained by the fixture simulating a historical database. The disposable direct SQLite connections now disable pooling, matching the broker.

The reviewed candidate passed 51 Release tests with the authentic GitHub case skipped locally. Codemetr reported zero numeric violations in 80 files and 137 types. All 17 changed C# files were bound for each of the five SOLID analyses with zero compilation errors and zero violations.

The handover digest is pinned independently in the delegation record. A subsequent recovery test introduces a mismatched pinned digest and verifies that reading, replaying admission and dispatching the already claimed worker all fail closed. The final local Release run passed 52 tests.

Two restore tests also remove a durable delegation link or restore it with an unresolvable parent. Child sessions record their parent in their own durable row. Mismatched custody blocks a new handover and the previously claimed child cannot dispatch as ordinary work. The final tree passed 54 Release tests with the authentic GitHub case skipped locally.
