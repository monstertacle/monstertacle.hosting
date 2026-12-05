# Hosting deployment lifecycle

Use [Release Quadlet instances](#release-quadlet-instances) for deployments
created by the release installer. The earlier sections cover source builds
and manually installed units. Keep the broker database and each worker ledger
in a separate persistent volume. Hosting owns their schema, worker identities,
trust scopes and leases. The MCP edge is stateless.

## Preflight and install

1. Select an exact application revision and record the image IDs or immutable
   digests for the broker, worker and edge. Check the host architecture against
   the images and qualify the revision on the target kernel, engine and storage
   driver. For rootless Quadlet, confirm the user manager, subordinate UID/GID
   mapping and SELinux labeling where applicable. Verify that application UID
   1654 can read its own configuration and write its own volume.
2. Provision the [configuration files](README.md#configuration). Verify the
   broker DNS name and CA, client certificate registrations, stable worker IDs
   and trust scopes, and matching issuer, audience and scope on broker and edge.
   Verify the chosen loopback port is free. Public ingress, certificate
   issuance and public issuer acceptance have their own prerequisites.
3. Run `bash deploy/smoke.sh --config-only` for Compose or
   `bash deploy/smoke.sh --quadlet --config-only` for Quadlet. These commands
   render generated fixtures. For your own deployment, review rendered
   configuration privately. Use `docker compose -p <project> -f deploy/compose.yaml
   config --quiet` to check interpolation. To inspect the full Compose model,
   keep the output private because it can contain resolved environment values.
   For Quadlet, use the rootless generator with `QUADLET_UNIT_DIRS` pointing at the
   prepared unit directory and `-user -dryrun` as supported by the installed
   version. Confirm that only the edge publishes a loopback port, that each
   `/run/hosting` bind is role-specific and read-only, and that only the broker
   and workers mount distinct state volumes. [Quadlet generator documentation](https://docs.podman.io/en/stable/markdown/podman-systemd.unit.5.html#debugging-a-limited-set-of-unit-files)
4. Use the [engine-specific installation instructions](README.md#docker-compose).
   Keep the same Compose project name or Quadlet volume names on later starts.
   Inspect every service's actual mounts, container ID and start time. Check
   the edge's HTTPS health and resource metadata using the expected CA, confirm
   anonymous MCP returns 401, and verify the worker registers and successfully
   claims over private broker mTLS. In an authorized environment, verify allowed
   callers can recover a known session and its results.

## Replace the edge serving certificate

Stage the replacement with the correct host names, chain, key and permissions.
Atomically replace the serving certificate in the mounted directory. Keep the
broker client identity and trust settings associated with the deployment. For
a PFX, replace the bundle as a single file. For PEM, stage a matched pair and
activate it with a coordinated configuration change before recreation.

- Compose from the selected project uses
  `docker compose -p <project> -f deploy/compose.yaml up -d --no-build --no-deps --force-recreate edge`.
- For a Quadlet instance named `example`, use
  `systemctl --user restart example-edge.service`. The source templates use
  `hosting-edge.service`. If you changed manually managed unit directives,
  validate them and reload the user manager first. Use the release installer
  lifecycle for changes to release-owned unit directives.

Confirm the edge container ID and served TLS identity changed. Compare broker
and worker container IDs, start times and mounted volumes with the previous
values. Repeat the health, worker mTLS, resource discovery and anonymous 401
checks. If the new serving certificate fails, reinstall the previous valid
certificate and repeat the edge-only recreation.

## Stop the stack and retain state

Quiesce admission at the approved ingress. Allow work to settle and record
outstanding jobs, worker leases and uncertain outcomes. Stop the edge, workers
and broker, as well as any helper that can write either volume. For Compose,
`docker compose -p <project> -f deploy/compose.yaml down` retains named
volumes. For Quadlet, use
`systemctl --user stop hosting-edge.service hosting-worker.service hosting-broker.service`
and include every additional worker unit. Confirm that the volumes still
exist and that no running container or host process has them mounted for
writing. Keep the deployment stopped for the duration of a coordinated backup.
[Compose down reference](https://docs.docker.com/reference/cli/docker/compose/down/)

Recreate with the same project or unit set and original named volumes. Check
for new container IDs, unchanged volume names, and expected persisted sessions
and worker observations. Re-run the transport and authentication checks from
installation.

## Cold archive and isolated restore

Use a private backup directory with restricted access. Record the archive set
as a single stopped-state capture with the image revision, engine and namespace
mapping, role-to-volume mapping, checksums and the configuration version needed
to recover it. Keep keys and configuration in their own approved custody.
Archive complete volumes, including any SQLite journal, WAL and shared-memory
sidecars that are present. A live copy of the SQLite main file can lose committed
transactions. [SQLite WAL documentation](https://sqlite.org/wal.html#the_wal_file)

With all writers stopped, select the engine and set `SOURCE_VOLUME` to the
inspected volume name and `ARCHIVE` to a new file in private storage. Repeat for
the broker and each worker. Run the helper in the same UID/GID mapping as
the workload storage. In the example the helper runs as namespace root.

```sh
ENGINE=podman                          # or docker, using the selected engine context
SDK=mcr.microsoft.com/dotnet/sdk:11.0
umask 077
"$ENGINE" volume inspect "$SOURCE_VOLUME" >/dev/null &&
  "$ENGINE" run --rm --network none --read-only --user 0:0 \
    -v "$SOURCE_VOLUME:/state:ro,nocopy" "$SDK" \
    tar --sort=name --numeric-owner --format=gnu -C /state -cf - . > "$ARCHIVE"
```

Treat a failed command as an incomplete archive. Record the SHA-256 of every
successful archive. Restore only verified archives from trusted custody.
Choose new, unique volume names on an isolated recovery host or engine context
and ensure they are absent before creating them. Repeat for each role, keeping
the original volumes available for rollback.

```sh
"$ENGINE" volume create "$RESTORE_VOLUME"
"$ENGINE" run --rm -i --network none --read-only --user 0:0 \
  -v "$RESTORE_VOLUME:/state:rw,nocopy" "$SDK" sh -ec '
    test -z "$(ls -A /state)"
    tar --numeric-owner --same-owner --same-permissions -C /state -xf -
  ' < "$ARCHIVE"
```

Before startup, re-archive each restored volume with the same options and
compare the SHA-256 against its source archive. Verify role ownership, expected
files and the image's schema compatibility. For Compose, use a separate
project and override the broker and worker volume entries with `external: true`
and their respective new names. For Quadlet, use separately named units and
set each `.volume` unit's `VolumeName=` to the corresponding restored volume.
Use isolated networks and a separate loopback port. Confirm rendered and
running mounts before permitting traffic.

Boot the restored stack with the application revision that wrote the archive.
Verify health, issuer discovery, anonymous denial and worker mTLS. In a
credentialed, isolated application check, look up known sessions and results,
check worker identity, and reconcile any outstanding leases or observations.
Keep restored workers away from live providers and shared queues during the
rehearsal. Qualify a different application revision against the restored copy
before using it for cutover. Rootless mapping and file metadata must be
validated on the destination. A successful same-engine rehearsal does not
establish cross-engine or cross-host portability.

## Cutover and rollback

Keep the previous image IDs, config and original stopped volume pair until
acceptance. Cut over only after isolated verification and only when there is
one active writer for each restored deployment role. Until the replacement
accepts writes or dispatches work, rollback can stop the replacement and
restart the old image and untouched volume pair. Once the replacement accepts
writes or creates external effects, reverting to the old snapshot can discard
new state or replay work. Quiesce both sides and reconcile admissions, results
and leases before a further cutover. Follow Hosting's schema compatibility
requirements before opening volumes written by another revision.
## Release Quadlet instances

Use the [verified release](release/README.md#download-and-verify) with the
rootless service account that owns Podman and the systemd user manager.
Choose your own instance name, private paths and loopback port. The examples
below assume an installation created by `install-quadlet.sh`.

```bash
set -euo pipefail
umask 077
instance=example
port=28443
config="$HOME/.config/monstertacle-hosting/$instance"
release="/path/to/extracted/deployment-bundle"
installer="$release/install-quadlet.sh"
backup_root="$HOME/.local/state/monstertacle-hosting/$instance/backups"
install -d -m 0700 "$backup_root"
backup=$(mktemp -d "$backup_root/recreation.XXXXXXXX")
inputs=("$instance" "$config" "$port")
# Append the same private drop-in directory if used for this instance.
# inputs+=("/path/to/operator-dropins")
roles=(broker worker worker-secondary)
units=("$instance-edge.service" "$instance-worker.service"
       "$instance-worker-secondary.service" "$instance-broker.service")
bash "$installer" check "${inputs[@]}"
```

### Back up and recreate a release instance

1. Close public ingress and any other admission route, allow work to settle
   and reconcile active or uncertain jobs. Record the deployed revision, live
   container IDs, worker identities, and the volume-to-role mapping. Back up
   the corresponding private configuration under restricted access. Use
   the identity provider's own backup procedure if that service is in scope.
2. Stop all four units and any other writer. Inspect every state mount and
   confirm no running container or host process can write to these volumes.
   The standard installer uses the names in the command below. Verify them
   against the running or last recorded mount configuration when operator
   drop-ins change storage.

   ```bash
   systemctl --user stop "${units[@]}"
   for role in "${roles[@]}"; do
       volume="systemd-$instance-$role-state"
       podman volume inspect "$volume" >/dev/null
       podman volume export "$volume" --output "$backup/$role.tar"
   done
   (cd "$backup" && sha256sum -- broker.tar worker.tar worker-secondary.tar > SHA256SUMS)
   ```

3. Archive the units and recreate the same instance with the same private
   inputs. The archive destination must be a new directory outside the
   Quadlet and runtime trees. The named volumes continue to hold the state.

   ```bash
   bash "$installer" retire "$instance" "$backup/units"
   bash "$installer" install "${inputs[@]}"
   ```

4. Confirm new container IDs, the expected image IDs and the same three
   volume identities. Check trusted HTTPS, issuer discovery, the expected
   anonymous denial, worker mTLS and retrieval of a known session and
   artifact by an authorized client. Run the
   [public ingress checks](public-ingress/README.md#verify-and-start-the-dedicated-socket)
   before reopening public traffic.

### Restore to a new release instance

Use a unique instance name, a distinct loopback port and isolated private
configuration. Keep restored workers away from live providers and queues.
If the private drop-ins refer to generated networks or units, adapt them to
the new instance. Restore and first qualify the release that produced the
backup. Qualify any target upgrade separately on the restored copy.

```bash
restored=example-recovery
restored_port=28444
restored_config="/path/to/private/recovery-config"
(cd "$backup" && sha256sum --strict -c SHA256SUMS)
for role in "${roles[@]}"; do
    volume="systemd-$restored-$role-state"
    if podman volume exists "$volume"; then
        printf 'Recovery volume already exists for %s\n' "$role" >&2
        exit 1
    fi
done
for role in "${roles[@]}"; do
    volume="systemd-$restored-$role-state"
    podman volume create "$volume"
    podman volume import "$volume" "$backup/$role.tar"
done
bash "$installer" check "$restored" "$restored_config" "$restored_port"
bash "$installer" install "$restored" "$restored_config" "$restored_port"
```

Pass the recovery drop-in directory to both commands if required. Verify
destination ownership, actual mounts, healthy services and known results
before routing traffic to the restored instance. Keep the original verified
release, backed-up inputs and stopped original volumes through acceptance.
The [cutover and rollback rules](#cutover-and-rollback) apply to either
instance. Before any new writes or external effects, close ingress and
retire the replacement. Reinstall the previous release with its original
inputs and unchanged volumes, then repeat the ingress checks. After new
writes or effects, reconcile both states before a further cutover.
