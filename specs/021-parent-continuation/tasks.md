# Qualification tasks

- [x] Prove the registration/acceptance gap before implementation.
- [x] Verify owner, project, route, revision, digest, distinct grants, revocation and duplicate receipts.
- [x] Verify restart, incompatible workers, missing local parent and one actual SDK follow-up against the retained parent.
- [x] Run the repository build, tests, secret checks and independent metrics/review.

The original HTTPS registration regression received 404 before implementation. The .NET 11 Release test suite passed 65 tests locally. The real GitHub OIDC test runs in its hosted job. An independent reviewer identified three restore cases. The tests now cover an earlier broker snapshot against a newer SDK timeline, a saved request bearing a different SDK submission fingerprint and loss of either durable mandate marker. The real worker reopens its leased SDK session and its original successful request after restart. A different worker registration on the same lane cannot claim the follow-up.

The ordinary Codemetr 0.5.0 guard covered 85 authored C# files and 145 types. There were no numeric violations, parse errors or skipped files. Compiler captures for eight projects bound all 21 changed C# files for S/O/L/I/D. A separate D check evaluated the service, contract, worker and legacy namespace boundaries. All changed-file analyses had zero compilation errors, review findings and violations. Full-source analysis also includes an existing generated regular-expression partial and a platform-specific conditional in WorkerRuntime. Native CI covers Linux and Windows.
