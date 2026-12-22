#!/usr/bin/env bash
# Build exactly the selected commit. Outputs stay out of the source checkout.
set -euo pipefail
if [[ $# -lt 1 || $# -gt 2 ]]; then
    echo "Usage: bash scripts/build-release.sh COMMIT [OUTPUT_DIRECTORY]" >&2
    exit 2
fi
root=$(git -C "$(dirname "$0")" rev-parse --show-toplevel)
commit=$(git -C "$root" rev-parse --verify --end-of-options "$1^{commit}")
mkdir -p "${2:-$root/bin/releases}"
out=$(cd "${2:-$root/bin/releases}" && pwd)
name="openkern-$commit.tar.gz"
if [[ -e "$out/$name" || -e "$out/$name.sha256" ]]; then
    echo "Release already exists. Choose another output directory for a new build." >&2
    exit 1
fi
work=$(mktemp -d "$out/.build-XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
git clone --quiet --local --no-hardlinks --no-checkout "$root" "$work/src"
cd "$work/src"
git -c advice.detachedHead=false checkout --quiet --detach "$commit"
# Previous releases can be rebuilt as upgrade inputs. Apply the current checks to candidates.
restore=(OpenKern.slnx --source https://api.nuget.org/v3/index.json)
if [[ -f scripts/verify-package-licenses.py ]]; then
    dotnet restore "${restore[@]}" '-p:WarningsAsErrors=NU1900%3BNU1903%3BNU1904'
    python3 scripts/verify-package-licenses.py
else
    dotnet restore "${restore[@]}"
fi
# Normalize source paths from the first compilation. CI mode also tells the
# WASM trimmer to preserve mapped symbol paths when rewriting dependencies.
release=(-c Release --no-restore -p:ContinuousIntegrationBuild=true)
dotnet test OpenKern.Tests "${release[@]}" --filter 'FullyQualifiedName~HeadlessReleaseRunsBothShippedApplicationsAfterRestart|FullyQualifiedName~StandaloneMigrationScriptAppliesTwiceAndPreservesWorkspaceData'
dotnet test OpenKern.slnx "${release[@]}"
bundle="$work/bundle"
dotnet publish OpenKern "${release[@]}" -p:UseAppHost=false -o "$bundle/host"
dotnet ef migrations script --idempotent --project OpenKern --configuration Release --no-build -o "$bundle/host/migrations.sql"
if [[ -f OpenKern.Client/OpenKern.Client.csproj ]]; then
    dotnet publish OpenKern.Client "${release[@]}" -o "$work/client"
    python3 scripts/verify-client-publish.py "$work/client/wwwroot"
    mv "$work/client/wwwroot" "$bundle/client"
fi
printf '%s\n' "$commit" > "$bundle/COMMIT"
if [[ -f RELEASE-NOTES.md ]]; then
    cp RELEASE-NOTES.md "$bundle/"
    cmp docs/specs/run-headless.md "$bundle/host/RUN.md"
    cmp OpenKern/wwwroot/schemas/workspace-definition.schema.json "$bundle/host/wwwroot/schemas/workspace-definition.schema.json"
    for example in examples/issue-tracker.json examples/inventory.json; do
        cmp "$example" "$bundle/host/$example"
    done
    test -s "$bundle/host/migrations.sql"
    for directory in "$bundle/host" "$bundle/client"; do
        cmp LICENSE "$directory/LICENSE"
        cmp THIRD-PARTY-NOTICES.txt "$directory/THIRD-PARTY-NOTICES.txt"
    done
fi
python3 "$root/scripts/verify-release.py" "$bundle"
COPYFILE_DISABLE=1 tar -czf "$work/$name" -C "$bundle" .
(cd "$work" && shasum -a 256 "$name" > "$name.sha256")
ln "$work/$name" "$out/$name"
ln "$work/$name.sha256" "$out/$name.sha256"
echo "Verified release: $out/$name"
