#!/usr/bin/env bash
set -Eeuo pipefail
umask 077

fail() { printf '%s\n' "$*" >&2; exit 1; }

action=${1:-}
stack=${2:-}
[[ "$stack" =~ ^[a-z][a-z0-9-]{0,40}$ ]] || fail "Specify a lowercase instance name."
[[ "$EUID" != 0 && "$(uname -sm)" == 'Linux x86_64' ]] || fail "Use a rootless Linux x86-64 account."
[[ "$(podman info --format '{{.Host.Security.Rootless}}')" == true ]] || fail "Use rootless Podman."

bundle=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
config_home=${XDG_CONFIG_HOME:-$HOME/.config}
units_root="$config_home/containers/systemd"
units="$units_root/$stack-release"
roles=(broker worker worker-secondary edge)
services=()
for role in "${roles[@]}"; do services+=("$stack-$role.service"); done
resources=("$stack-private-network.service" "$stack-outbound-network.service")
for role in broker worker worker-secondary; do resources+=("$stack-$role-state-volume.service"); done
# shellcheck source=deploy/smoke-config.sh
source "$bundle/smoke-config.sh"

systemctl --user show-environment >/dev/null || fail "Start the systemd user manager first."
runtime=${XDG_RUNTIME_DIR:?Set XDG_RUNTIME_DIR for the systemd user manager}
exec 9>"$runtime/monstertacle-hosting-$stack.lock"
flock -n -x 9 || fail "Another installer is using this instance."

if [[ "$action" == retire ]]; then
    [[ $# == 3 && -f "$units/.hosting-release" && ! -L "$units" ]] ||
        fail "Usage: install-quadlet.sh retire INSTANCE ARCHIVE_DIRECTORY"
    archive=$(realpath -m -- "$3")
    [[ ! -e "$archive" && ! -L "$archive" && -d "${archive%/*}" &&
        "$archive" != "$units_root/"* && "$archive" != "$runtime/"* ]] ||
        fail "Use a new archive directory outside the Quadlet and runtime trees."
    for service in "${services[@]}" "${resources[@]}"; do
        source_path=$(systemctl --user show --property=SourcePath --value "$service")
        [[ "$source_path" == "$units/"* ]] || fail "An installed service has a different owner."
    done
    systemctl --user stop "${services[@]}"
    systemctl --user stop "${resources[@]}"
    mv -T -- "$units" "$archive"
    systemctl --user daemon-reload
    printf 'Hosting instance retired. Persistent volumes are retained.\n'
    exit
fi

[[ ( "$action" == check || "$action" == install ) && ( $# == 4 || $# == 5 ) ]] ||
    fail "Usage: install-quadlet.sh check|install INSTANCE CONFIG_DIRECTORY EDGE_PORT [PRIVATE_DROPINS]"
HOSTING_CONFIG_DIR=$(realpath -e -- "$3") || fail "The private configuration directory must exist."
HOSTING_EDGE_PORT=$4
if ! [[ "$HOSTING_EDGE_PORT" =~ ^[1-9][0-9]{3,4}$ ]] ||
    (( HOSTING_EDGE_PORT < 1024 || HOSTING_EDGE_PORT > 65535 )); then
    fail "Choose a loopback port between 1024 and 65535."
fi
[[ -d "$HOSTING_CONFIG_DIR" && "$HOSTING_CONFIG_DIR" != "$bundle" &&
    "$HOSTING_CONFIG_DIR" != "$bundle/"* ]] || fail "Keep private inputs outside the release."
for role in "${roles[@]}"; do
    [[ -d "$HOSTING_CONFIG_DIR/$role" && -r "$HOSTING_CONFIG_DIR/$role.env" ]] ||
        fail "Provide private configuration for each Hosting role."
done

tag=$(<"$bundle/version")
revision=$(<"$bundle/revision")
[[ "$tag" =~ ^deploy-v[0-9]+\.[0-9]+\.[0-9]+$ && "$revision" =~ ^[0-9a-f]{40}$ ]] ||
    fail "Use an extracted deployment release."
for target in control-plane mcp-host worker-host; do
    ref="localhost/monstertacle-hosting-$target:$tag"
    read -r published archived < <(awk -F '\t' -v ref="$ref" '$1==ref {print $2, $3}' "$bundle/image-ids.tsv") ||
        fail "Missing release image manifest entry."
    read -r actual platform < <(podman image inspect --format '{{.Id}} {{.Os}}/{{.Architecture}}' "$ref" 2>/dev/null) ||
        fail "Load the verified release images before installing."
    actual=sha256:${actual#sha256:}
    [[ "$platform" == linux/amd64 && ( "$actual" == "$published" || "$actual" == "$archived" ) ]] ||
        fail "A loaded image differs from the release manifest."
done

mkdir -p -- "$units_root"
work=$(mktemp -d "$config_home/.hosting-install.XXXXXXXX")
published=false
committed=false
cleanup() {
    local status=$?
    if [[ "$published" == true && "$committed" == false ]]; then
        if systemctl --user stop "${services[@]}" >/dev/null 2>&1; then
            systemctl --user stop "${resources[@]}" >/dev/null 2>&1 || status=1
            mv -T -- "$units" "$work/rejected"
            systemctl --user daemon-reload || status=1
        else
            printf '%s\n' "The new installation could not be stopped. Inspect its services." >&2
        fi
    fi
    rm -rf -- "$work"
    exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
rendered="$work/quadlet"
render_quadlet_files "$stack" "$rendered" "$bundle/quadlet"
for role in worker worker-secondary edge; do
    printf '\n[Install]\nWantedBy=default.target\n' >> "$rendered/$stack-$role.container"
done
printf '%s\n%s\n' "$tag" "$revision" > "$rendered/.hosting-release"

if [[ $# == 5 ]]; then
    site=$(realpath -e -- "$5") || fail "The private drop-in directory must exist."
    [[ -d "$site" && "$site" != "$bundle" && "$site" != "$bundle/"* ]] ||
        fail "Keep private drop-ins outside the release."
    shopt -s nullglob
    for directory in "$site"/*; do
        role=${directory##*/}
        [[ "$role" =~ ^(broker|edge|worker|worker-secondary)\.container\.d$ && -d "$directory" && ! -L "$directory" ]] ||
            fail "Only role-specific Quadlet drop-in directories are supported."
        install -d -m 0700 "$rendered/$stack-$role"
        for file in "$directory"/*; do
            [[ "${file##*/}" =~ ^[a-zA-Z0-9_-]+\.conf$ && -f "$file" && ! -L "$file" ]] ||
                fail "Quadlet overrides must be regular .conf files."
            install -m 0600 "$file" "$rendered/$stack-$role/"
        done
    done
fi

# Dry-run input is private, including diagnostics from vendor or operator settings.
generator=$(quadlet_generator)
if ! QUADLET_UNIT_DIRS="$rendered" "$generator" -user -dryrun > "$work/rendered" 2> "$work/diagnostics"; then
    fail "Quadlet rejected the private deployment configuration."
fi
for service in "${services[@]}"; do
    grep -Fxq -- "---$service---" "$work/rendered" || fail "Quadlet did not generate all Hosting services."
done

if [[ "$action" == check ]]; then
    printf 'Release %s passed Quadlet preflight.\n' "$tag"
    exit
fi
if [[ -e "$units" || -L "$units" ]]; then
    if ! [[ -d "$units" && ! -L "$units" ]] ||
        ! diff --recursive --brief --no-dereference "$rendered" "$units" >/dev/null; then
        fail "Installed units differ; retire or upgrade the existing instance explicitly."
    fi
    for service in "${services[@]}" "${resources[@]}"; do
        [[ "$(systemctl --user show --property=SourcePath --value "$service")" == "$units/"* ]] ||
            fail "An installed unit resolved to another source."
    done
    systemctl --user start "${services[@]}"
    printf 'Hosting release %s is already installed.\n' "$tag"
    exit
fi
for service in "${services[@]}" "${resources[@]}"; do
    [[ "$(systemctl --user show --property=LoadState --value "$service")" == not-found ]] ||
        fail "The instance name conflicts with an existing systemd unit."
done
mv -T -- "$rendered" "$units"
published=true
systemctl --user daemon-reload
systemctl --user start "${services[@]}"
for service in "${services[@]}"; do
    [[ "$(systemctl --user show --property=SourcePath --value "$service")" == "$units/"* ]] ||
        fail "An installed unit resolved to another source."
    systemctl --user is-active --quiet "$service"
done
committed=true
printf 'Installed Hosting release %s. Verify application readiness before opening ingress.\n' "$tag"
