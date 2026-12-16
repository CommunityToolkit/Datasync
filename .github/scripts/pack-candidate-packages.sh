#!/usr/bin/env bash
set -euo pipefail

output=${1:?Usage: pack-candidate-packages.sh OUTPUT_DIRECTORY [VERSION]}
version=${2:-11.0.0}
mkdir -p "$output"
output=$(cd "$output" && pwd)
cd "$(dirname "$0")/../.."

# Build only the shipping projects, not the tests or platform-specific samples.
for project in src/*/*.csproj; do
  dotnet pack "$project" --configuration Release --output "$output" \
    -p:GeneratePackageOnBuild=false -p:Version="$version" -p:PackageVersion="$version"
done
