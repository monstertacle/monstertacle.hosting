# Tasks

- [x] T001 Specify ownership, preserved behavior and acceptance for HTTP verification.
- [x] T002 Split HTTP scenarios and fixtures by their verified responsibility and type the workflow claim variants.
- [x] T003 Use a typed request feature for the authenticated worker and deny worker endpoints if the feature is missing.
- [x] T004 Verify Release tests, test discovery and synthetic OIDC exchange.
- [x] T005 Compare exact-tree Codemetr evidence and run the staged secret scan.
- [x] T006 Record local acceptance and the authenticated workflow dependency.

## Local acceptance

The .NET 11 Release suite passed 38 tests, with the live OIDC test skipped. Test discovery returned the same 39 test cases by method and arguments, and the existing workflow filter still selects `BrokerHttpTests.HostedGitHubOidcSmoke`. Both local workload tests passed with generated credentials and disposable HTTPS endpoints. Codemetr 0.5.0 reported zero numeric findings in the tracked-source candidate, down from nine. The staged secret scan passed.

The repository's protected `main` workflow must issue an authentic GitHub OIDC assertion to exercise `HostedGitHubOidcSmoke`. That acceptance depends on the workflow run at the released revision. The local synthetic issuer cannot supply that evidence.
