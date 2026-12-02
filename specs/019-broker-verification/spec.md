# Feature 019: Broker HTTP verification

**Feature branch** `019-broker-verification`

## Scenarios and acceptance

1. A maintainer can locate credential, session, worker and result scenarios by the contract each exercises. Every existing HTTP scenario remains discoverable under its original test method name, including the hosted workload test selected by its name in CI.
2. A maintainer can change fixture policy, issuer responses or persisted test evidence at the owner of that state. Tests still use real HTTPS and the same certificate, JWT, current-grant and persistence checks. A caller without the right certificate or bearer grant is denied, and a denied submission leaves no durable admission.
3. An operator can exercise the OIDC exchange locally with generated keys. Synthetic tests cover issuer, signature, audience, workflow claims, resource binding and revocation. A protected main workflow independently qualifies an authentic GitHub assertion against disposable endpoints.

## Requirements

- **FR-001** Preserve the public route, authorization order, response, persistence and recovery contracts in features 001, 002, 003 and 005.
- **FR-002** Give the HTTP fixture's authentication, host setup, policy and persistence independent owners. Group the synthetic GitHub assertion's related workflow claims so each negative test identifies the claim it changes.
- **FR-003** Preserve test discovery and existing assertions while allowing locally deterministic HTTPS verification. Keep generated keys, access tokens and endpoint details inside disposable fixtures.

## Success criteria

- **SC-001** The Release run passes all credential-free tests. Test names and deterministic assertion coverage match the baseline. The live test remains selectable by the workflow's existing filter.
- **SC-002** The same tracked-source Codemetr 0.5.0 analysis reports that all nine findings in the HTTP test fixture and its tests are resolved without changes to tool settings, exclusions or thresholds.
- **SC-003** Record the candidate's exact test and analysis evidence, staged secret scan, and the separate hosted qualification dependency.
