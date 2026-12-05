# Configured model workers

The deployment archive contains the chiseled .NET 11 worker. Its optional
`model-gateway` mode runs text requests through the existing Agent Framework
registration and broker claim protocol. MCP users select their authorized
project. The broker assigns its configured lanes, and each worker selects its
profile from private startup configuration.

## Configure a lane

Copy the example fields into the lane's private worker environment file. Keep
the existing broker connection, certificate, and state configuration. Assign
each worker its own broker client certificate, trust scope and state volume.
Set the exact HTTPS chat-completions URL, model or deployment identifier,
instructions and output token limit. Use a separately scoped gateway credential
with provider-side rate and spend limits. Mount the bearer file read-only below
that worker's private configuration directory. Give the runtime user read access
through the mount while restricting the enclosing directory on the host. Keep
the file content, account identifiers, hostnames and addresses in private
configuration. Credential rotation requires a worker restart.

Apply `model-worker/compose.yaml` after the release bundle's `compose.yaml` to
opt both workers in. For a named Quadlet instance, run the following from the
extracted bundle with the intended name, private configuration and port.
Merge these files into the existing private drop-in directory if the
instance already has other overrides.

```bash
instance=example
port=28443
config="$HOME/.config/monstertacle-hosting/$instance"
dropins="$config/quadlet-overrides"
umask 077
for role in worker worker-secondary; do
    install -d -m 0700 "$dropins/$role.container.d"
    sed "s/^Network=hosting-outbound\.network$/Network=$instance-outbound.network/" \
        model-worker/quadlet/50-model.conf > "$dropins/$role.container.d/50-model.conf"
done
bash install-quadlet.sh check "$instance" "$config" "$port" "$dropins"
bash install-quadlet.sh install "$instance" "$config" "$port" "$dropins"
```

The generated outbound network carries the instance name. Enable one lane
by applying the drop-in only to its worker. For changes to an existing
deployment, follow the
[release lifecycle](https://github.com/monstertacle/monstertacle.hosting/blob/main/deploy/lifecycle.md#back-up-and-recreate-a-release-instance)
before applying changed units. The opt-in adds outbound connectivity without
publishing a worker port. Apply an egress policy for the configured gateway
and use system certificate validation. Keep bearer credentials inside the
trusted gateway boundary and disable retries after dispatch there.

## Gateway protocol

The configured address ends in `/chat/completions`. The worker sends one
non-streaming JSON request with `model`, `messages`, `max_completion_tokens`,
`n: 1` and `stream: false`. Qualify the gateway's actual model routing, token
limit enforcement and status code contract before enabling it. A successful
reply is a single assistant text choice with `finish_reason: stop`. The contract
treats 401, 403 and 429 as confirmed failed gateway requests before inference. A gateway that
can emit those statuses after dispatch needs a different adapter or must remap
them to an ambiguous error. A response with `length` or `content_filter` is a
confirmed failed completion without a published partial result. Transport
failure, a redirect, an unsupported response or an unclassified status is
ambiguous. See the [chat-completions wire format](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create).

## Change profiles and handle uncertainty

The broker assigns work by lane. Keep the model, gateway routing, instructions
and profile revision identical across replicas in each lane. Before switching
models, drain queued and running jobs or admit new work through a new lane.
Keep the state volume and profile revision available for reconciliation. Never
recreate a worker identity or delete its state to clear a claim.

A warning containing the job ID and the broker's `unknown` execution certainty
indicate that the worker cannot confirm the remote outcome. It retains the
assignment, occupying one worker slot. Keep its state, investigate the outcome
with the gateway operator, and keep healthy lanes available. This adapter cannot
verify a remote cancel or clear an ambiguous job automatically. A routine
restart keeps the claim. Monitor for this warning and qualify the operational
recovery boundary before broad rollout.

The public release performs source-free synthetic HTTPS checks on hosted Compose
and Quadlet runners. For private live acceptance, provision two approved lane
profiles on hosted infrastructure and use short non-sensitive tasks. Check both
lane artifacts and the gateway's routing and usage records. Keep credentials,
site-specific settings and acceptance evidence private.
