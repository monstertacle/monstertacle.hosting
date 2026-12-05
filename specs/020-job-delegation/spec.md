# Delegate a confirmed handover to one child lane

A project operator needs to send a follow-up to a specific role, inspect the result from a new client, and explicitly accept the exact evidence. The broker owns this decision across clients and worker restarts.

1. An authenticated owner reads the handover for a specific parent session and job. Only a verified successful, confirmed-ended job qualifies. Its result-manifest digest identifies the handover, and its broker disposition starts at revision zero.
2. With the current revision, parent digest, stable mutation ID and task, the owner selects one child lane on an explicitly configured parent-to-child route in the same project. The broker admits exactly one ordinary child session and one job. A race, stale revision, alternate owner, unregistered pair or changed mutation payload cannot create a second child. An identical authorized retry returns its original receipt.
3. The owner tracks the child using the existing session, result and artifact operations. The broker checks current delegation authority again before worker dispatch. The child inherits the project's configured worker and operator-selected profile.
4. The owner explicitly accepts one successful, confirmed-ended child result by its exact aggregate digest, child session ID, mutation ID and pending parent revision. The broker checks current grants and artifact bytes even on replay. A generic session acceptance, worker completion or task text cannot advance the parent disposition. A second mutation cannot accept the same handover. The receipt is recoverable after restart.

Each parent job supports one delegated handover. Its disposition has revisions 0 (available), 1 (delegated), and 2 (accepted). Native conversation continuation, automatic parent execution, reassignment, and cross-project delegation require separate operator decisions. Historical sessions remain readable after schema upgrade.
