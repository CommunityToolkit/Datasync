#!/usr/bin/env bash
set -euo pipefail

template_package=${1:?Expected template package path}
candidate_feed=${2:?Expected candidate package directory}
: "${ConnectionStrings__DefaultConnection:?Expected disposable SQL Server connection string}"

template_package=$(cd "$(dirname "$template_package")" && pwd)/$(basename "$template_package")
candidate_feed=$(cd "$candidate_feed" && pwd)

scratch=$(mktemp -d)
app_pid=
cleanup() {
  if [[ -n "$app_pid" ]]; then
    kill "$app_pid" 2>/dev/null || true
    wait "$app_pid" 2>/dev/null || true
  fi
  rm -rf "$scratch"
}
trap cleanup EXIT

# Use an isolated template hive so the installed package cannot be shadowed.
dotnet new install "$template_package" --debug:custom-hive "$scratch/hive"
dotnet new datasync-server --name TemplateSmokeTest --output "$scratch/app" --debug:custom-hive "$scratch/hive"
cd "$scratch/app"

if grep -Eq '\{NUGET_VERSION\}|\{SECRETS-GUID\}' TemplateSmokeTest.csproj; then
  echo "Unreplaced template token in TemplateSmokeTest.csproj" >&2
  cat TemplateSmokeTest.csproj >&2
  exit 1
fi

cat > NuGet.Config <<EOF
<configuration>
  <packageSources>
    <clear />
    <add key="candidates" value="$candidate_feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="candidates"><package pattern="CommunityToolkit.Datasync.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
EOF
# A clean cache makes source mapping effective even if this version is published.
export NUGET_PACKAGES="$scratch/packages"
dotnet restore
dotnet build --no-restore
dotnet tool install dotnet-ef --version 11.0.1 --tool-path "$scratch/tools"
"$scratch/tools/dotnet-ef" dbcontext info --no-build

dotnet bin/Debug/net11.0/TemplateSmokeTest.dll --urls http://127.0.0.1:5179 > "$scratch/server.log" 2>&1 &
app_pid=$!
url=http://127.0.0.1:5179/tables/todoitem
for ((attempt=0; attempt<60; attempt++)); do
  if curl --fail --silent --max-time 2 "$url" >/dev/null; then
    # Querying and inserting verifies startup, routing, serialization, and SQL access.
    curl --fail --silent --show-error --max-time 10 "$url" | jq -e '.items == []' >/dev/null
    curl --fail --silent --show-error --max-time 10 -H 'Content-Type: application/json' \
      -d '{"title":"smoke test","isComplete":false}' "$url" | jq -e '.title == "smoke test"' >/dev/null
    curl --fail --silent --show-error --max-time 10 "$url" | jq -e '.items | length == 1' >/dev/null
    exit 0
  fi
  if ! kill -0 "$app_pid" 2>/dev/null; then
    break
  fi
  sleep 1
done
cat "$scratch/server.log" >&2
exit 1
