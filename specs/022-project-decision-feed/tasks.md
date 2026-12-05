# Tasks

- [x] T001 Prove a missing bound feed entry point with a real synthetic parent, child and worker failure.
- [x] T002 Persist one verified post-upgrade transition and expose a bounded page over authenticated HTTPS/MCP.
- [x] T003 Exercise replay, evidence refinement, upgrade, grant/route revocation, source scope, success and actual MCP discovery/read.
- [x] T004 Run the complete test suite, Codemetr and staged secret checks, and document operation and limits.

The original HTTPS test failed with 404 at the new page. An independent review found a valid parent and child started under different logins of the same principal. An additional red test returned an empty page for that delegating login. The corrected projection publishes exclusively to the subject that admitted the child. Two independent reviewers verified the source, scope and cursor semantics. A separate HTTPS/MCP run produced 33 real child failures, read two pages across restart, retried a rejected child acceptance and removed grants on an established connection.

Release verification ran 77 tests locally with one hosted-only OIDC test skipped. Codemetr.CSharp 0.5.0 checked 95 authored C# sources and 156 types with zero numeric violations, parse errors and skipped files. Eight compiler contexts covered all 16 changed C# sources for each S/O/L/I/D principle with zero compilation, review or violation findings. The separate D boundary check passed all 16 changed sources. The full-source Linux capture reports an existing conditional in WorkerRuntime. Native host CI exercises Linux and Windows.
