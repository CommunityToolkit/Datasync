# TodoApp sample prerequisites

The Datasync 11.0.0 samples target .NET 11. For .NET 10, use the corresponding 10.x release branch or tag and its sample instructions. To build from an unreleased 11.0.0 checkout, restore the package-based samples against packages built from that checkout; published 10.x packages are not a substitute. The server examples that reference source projects do not need this local feed.

The validated toolchain for the 11.0.0 migration ([PR #655](https://github.com/CommunityToolkit/Datasync/pull/655)) was:

| Target | Toolchain and minimums |
| --- | --- |
| Common | .NET SDK **11.0.101**; workloads from **11.0.101.1**. Run Uno commands from `samples/todoapp/TodoApp.Uno` so its `global.json` applies. |
| Android | .NET Android **37.2.65**, Android SDK platform/API **37.2** and Microsoft OpenJDK **21**. Samples set a minimum of Android 7.0 (API **24**). |
| iOS | .NET iOS **27.2.11078**, Xcode **27.2** (27B52) and iOS **27.2** simulator runtime on Apple Silicon (`iossimulator-arm64`). Samples set a minimum of iOS **18.0**. Match Xcode and the .NET workload rather than automatically using the newest Xcode. |
| Windows | Use Windows for WPF, WinUI 3 and MAUI Windows. WinUI 3 and MAUI target Windows SDK **10.0.19041.0** and declare minimum **10.0.17763.0**; Uno targets **10.0.26100**. These project settings are not a certification of every Windows version. |
| Browser | Uno Browser WASM uses the `wasm-tools` workload from the same set. Blazor WASM is an [online-only configuration](../../in-depth/client/advanced/blazor-wasm.md). |

The samples use Avalonia **12.2.2**, MAUI Controls **11.0.20**, and Uno SDK **7.0.22** (Uno.WinUI **7.0.65**). Uno has no Mac Catalyst target. The iOS jobs verify simulator startup; other platform jobs compile the samples. This is not coverage of physical devices, release signing, or all native SQLite/runtime combinations.
