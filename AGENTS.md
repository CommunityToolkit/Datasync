# Agent Notes

Guidance for coding agents working in this repository.

## Testing samples

The `samples/` directory contains many platform-specific projects (Blazor WASM,
MAUI, Uno, Avalonia, WPF, WinUI3, MVC, etc.). Most of these require platform
SDKs, mobile workloads, or OS-specific tooling (e.g. Windows, iOS/Android
workloads, WinUI3) that are **not** guaranteed to be installed in an agent's
local environment. Do not assume `dotnet build`/`dotnet workload` for these
projects will succeed locally, and do not spend time trying to install missing
workloads just to validate a samples change.

Validate sample changes through the upstream pull request's `Build Samples`
CI. Do not build the samples locally or manually dispatch `build-samples.yml`
with `gh workflow run`: iOS jobs have repeatedly failed on manual dispatches
but work in PR CI.

1. Push your branch to your fork (`origin`), not upstream.
2. Open a pull request against `CommunityToolkit/Datasync`. Do not wait for a
   pre-PR sample run; the PR triggers `Build Samples` automatically.
3. Watch the PR checks (`gh pr checks <pr-url> --watch`). Review the jobs for
   the affected samples and the `All samples built` aggregation job. If a
   fix is needed, push it to the same branch and watch the new PR run.

**Timing:** a full `Build Samples` run across all sample projects takes
approximately **6 minutes** end-to-end. Individual jobs (e.g.
`todoapp-blazor-wasm`) typically finish in well under a minute, but slower
jobs (Windows, Uno iOS) can take several minutes each, and they
run in parallel. Plan polling/wait times accordingly — don't assume the run
is stuck if it's still going after a minute or two; do check back in if it
hasn't completed after ~6-8 minutes.
