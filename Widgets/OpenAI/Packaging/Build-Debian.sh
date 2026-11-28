#!/usr/bin/env bash
set -euo pipefail

root=$(cd -- "$(dirname -- "$0")/.." && pwd)
channel=${OPENAI_USAGE_CHANNEL:-local}
case "$channel" in
    local|public) ;;
    *) printf 'Invalid package channel: %s\n' "$channel" >&2; exit 1 ;;
esac
default_output="$root/artifacts/installers/$channel/linux-amd64"
requested=${1:-"$default_output"}
output=$(realpath -m -- "$requested")
managed=false
if [[ "$requested" == "$default_output" || "$output" == "$default_output" ]]; then
    if [[ "$output" != "$default_output" ]]; then
        printf 'The managed installer path is redirected: %s\n' "$requested" >&2
        exit 1
    fi
    managed=true
fi
cd -- "$root"
version=$(python3 -c 'import xml.etree.ElementTree as ET; print(ET.parse("Directory.Build.props").findtext(".//Version"))')
mkdir -p -- "$output"
installer="$output/openai-usage_${version}-1_amd64.deb"
if ! "$managed" && [[ -e "$installer" || -L "$installer" ]]; then
    printf 'Choose a new output directory. Installer already exists: %s\n' "$installer" >&2
    exit 1
fi
stage=$(mktemp -d "$output/.openai-usage-XXXXXX")
trap 'rm -rf -- "$stage"' EXIT
payload="$stage/payload"
export NUGET_PACKAGES="$stage/nuget"

dotnet publish Backend/OpenAIUsage.Backend.csproj -c Release -r linux-x64 --self-contained false -o "$payload/backend"
test -f "$payload/backend/OpenAIUsage.Backend"
test -f "$payload/backend/OpenAIUsage.Backend.runtimeconfig.json"
mkdir -p -- "$payload/Linux" "$payload/licenses"
cp -- Linux/*.py Linux/run.sh "$payload/Linux/"
cp -R -- Branding "$payload/Branding"
while IFS= read -r -d '' notice; do
    relative=${notice#"$NUGET_PACKAGES/"}
    cp -- "$notice" "$payload/licenses/${relative//\//-}"
done < <(find "$NUGET_PACKAGES" -mindepth 3 -maxdepth 3 -type f \( -iname 'license*' -o -iname 'notice*' -o -iname 'third*party*' \) -print0)
candidate="$stage/${installer##*/}"
python3 Packaging/package.py deb "$payload" "$candidate"
test -s "$candidate"
if "$managed"; then
    lock="$output/.publish.lock"
    [[ ! -L "$lock" && ! -L "$installer" ]]
    exec 9>"$lock"
    flock 9
    mv -T -- "$candidate" "$installer"
    for previous in "$output"/openai-usage_*-1_amd64.deb; do
        name=${previous##*/}
        if [[ "$previous" != "$installer" && -f "$previous" && ! -L "$previous" &&
              "$name" =~ ^openai-usage_[0-9]+(\.[0-9]+){2,3}-1_amd64\.deb$ ]]; then
            rm -- "$previous"
        fi
    done
else
    # A new directory entry must fail if a file appeared after the initial check.
    ln -T -- "$candidate" "$installer"
fi
printf 'DEB: %s\n' "$installer"
