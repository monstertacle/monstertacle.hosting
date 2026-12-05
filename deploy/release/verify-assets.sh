#!/usr/bin/env bash
# Run the release acceptance from a clean extraction, with only the selected engine.
set -euo pipefail
umask 077

mode=${1:?Usage: verify-assets.sh compose|quadlet TAG ASSETS [EXPECTED_REVISION]}
tag=${2:?Specify the deployment release tag}
assets=$(realpath -- "${3:?Specify the assets directory}")
revision=${4:-}
case "$mode" in
    compose) engine=docker ;;
    quadlet) engine=podman ;;
    *) exit 2 ;;
esac
[[ "$tag" =~ ^deploy-v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]]
name="monstertacle-hosting-$tag-linux-amd64"
bundle="$name-bundle.tar.gz"
images="$name-images.tar.gz"
scratch=$(mktemp -d "${TMPDIR:-/tmp}/hosting-verify-release.XXXXXXXX")
trap 'rm -rf -- "$scratch"' EXIT
mapfile -t sums < "$assets/SHA256SUMS"
[[ ${#sums[@]} == 2 && "${sums[0]:66}" == "$bundle" && "${sums[1]:66}" == "$images" ]]
(cd -- "$assets" && sha256sum --strict --check SHA256SUMS)
tar --same-permissions -xzf "$assets/$bundle" -C "$scratch"
cd -- "$scratch/$name"
[[ "$(cat version)" == "$tag" ]]
grep -Fxq "tag=$tag" README.md
for guide in enrollment keycloak model-worker; do
    test -f "$guide/README.md"
    grep -Fq "]($guide/README.md" README.md
    if grep -Fq "](../$guide/README.md" README.md; then exit 1; fi
done
[[ -f install-quadlet.sh && ! -L install-quadlet.sh && "$(stat -c %a install-quadlet.sh)" == 755 ]]
bash -n install-quadlet.sh
if [[ -n "$revision" ]]; then [[ "$(cat revision)" == "$revision" ]]; fi
if [[ -n "$(find . \( -name .git -o -name '*.cs' -o -name '*.csproj' -o -name Dockerfile \) -print -quit)" ]]; then
    printf 'Unexpected checkout or application source in the bundle.\n' >&2
    exit 1
fi
if ! cmp -s - <(find enrollment keycloak -mindepth 1 ! -type d -printf '%p %y\n' | LC_ALL=C sort) <<'EOF_FILES'
enrollment/README.md f
enrollment/compose.yaml f
enrollment/enroll.sh f
enrollment/policy.example.json f
enrollment/quadlet/hosting-broker.container.d/50-enrollment.conf f
enrollment/quadlet/hosting-edge.container.d/50-enrollment.conf f
keycloak/README.md f
keycloak/apply-shared-client.sh f
keycloak/bootstrap.compose.yaml f
keycloak/clients.example.json f
keycloak/compose.yaml f
keycloak/enroll-user.sh f
keycloak/init-database.sh f
keycloak/nginx.conf f
keycloak/render-realm.sh f
keycloak/shared-client.example.json f
keycloak/start-proxy.sh f
keycloak/start-reference.sh f
EOF_FILES
then
    printf 'Unexpected enrollment or Keycloak bundle entries.\n' >&2
    exit 1
fi
[[ "$(stat -c %a keycloak/init-database.sh)" == 755 &&
    "$(stat -c %a keycloak/start-reference.sh)" == 644 &&
    "$(stat -c %a keycloak/start-proxy.sh)" == 644 &&
    "$(stat -c %a keycloak/nginx.conf)" == 644 ]] || {
    printf 'The Keycloak container mount files have unexpected permissions.\n' >&2
    exit 1
}
if ! cmp -s - <(find model-worker -mindepth 1 ! -type d -printf '%p %y\n' | LC_ALL=C sort) <<'EOF_MODELS'
model-worker/README.md f
model-worker/compose.yaml f
model-worker/quadlet/50-model.conf f
model-worker/worker.env.example f
EOF_MODELS
then
    printf 'Unexpected model worker bundle entries.\n' >&2
    exit 1
fi
"$engine" load --input "$assets/$images"
bash ./quickstart.sh "$mode"
bash ./quickstart.sh "$mode" enrollment
bash ./quickstart.sh "$mode" model
if [[ "$mode" == compose ]]; then bash ./quickstart.sh compose keycloak; fi
