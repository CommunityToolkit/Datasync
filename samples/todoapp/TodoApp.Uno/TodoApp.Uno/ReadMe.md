# TodoApp.Uno

See the [Uno sample guide](../../../../docs/samples/todoapp/unoplatform.md) for setup and smoke-test steps.

## Template baseline

This sample was refreshed in place against `Uno.Templates@7.0.22`, which generates a project using `Uno.Sdk` 7.0.22 (`Uno.WinUI` 7.0.65). Generate the comparison project outside this repository:

```sh
dotnet new install Uno.Templates@7.0.22
dotnet new unoapp -n TodoApp.Uno -tfm net11.0 -preset blank -presentation mvvm \
  -theme fluent -platforms android ios windows wasm desktop -renderer skia \
  -toolkit -shell -di -nav regions -http none -tests none -skip
```

- The platform hosts, region navigation, and Visual Studio launch profiles already match the template's approach. The sample keeps its own app identity, assets, Todo route, SQLite initialization before navigation, .NET SDK selection, and mobile OS minimums. On iOS it uses a single scene and requires arm64. WinAppSDK uses native WinUI; the other heads use Skia.
- The sample has no Refit client, Lottie animation, or direct use of `System.IO.Packaging`. EF Core SQLite 11.0.1 already brings `SQLitePCLRaw.bundle_e_sqlite3` 3.0.5, so the old direct pin is no longer needed.
- The SDK's Windows Debug App MCP package requests SkiaSharp 4.151.1, but its binaries and Hot Design reference assembly version 4.156.0. The sample aligns the Windows package to the SDK's 4.156.0 version rather than suppressing `MSB3277`.