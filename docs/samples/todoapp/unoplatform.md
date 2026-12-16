# TodoApp client for Uno Platform

See the [.NET 11 sample prerequisites](prerequisites.md). Run CLI commands from `samples/todoapp/TodoApp.Uno`. The sample has no Mac Catalyst target. For macOS, use `net11.0-desktop`.

!!! info
    The Uno Platform sample has been kindly contributed to the community by [@trydalch](https://github.com/trydalch).

## Run the application first

The Uno Platform sample uses an in-memory Sqlite store for storing its data.  To run the application locally:

* [Configure Visual Studio for Uno Platform development](https://platform.uno/visual-studio/).
* Open `samples/todoapp/TodoApp.Uno/TodoApp.Uno.sln` in Visual Studio.
* Select a target (in the top bar), then press F5 to run the application.
    * For Windows, select **TodoApp.Uno (WinAppSDK Packaged)**.
    * For macOS, Linux or Windows (Skia rendering), select the `net11.0-desktop` head.  This is the supported way to run the sample on macOS.
    * For Android or iOS, select an emulator or simulator from the target selection drop-down.
    * For a browser, select **TodoApp.Uno (WebAssembly)**. In VS Code, open the `samples/todoapp/TodoApp.Uno` folder and use the **Uno Platform WebAssembly Debug (Chrome)** or **Uno Platform WebAssembly Debug (Edge)** launch configuration.

To smoke-test the sample without a server, add a Todo, mark it complete, and refresh the list. The Todo should still be present and complete. Restart the app (or reload the browser page) to start with an empty list: SQLite runs in memory, and this sample does not demonstrate durable browser storage.

If you bump into issues at this point, ensure you can properly develop and run Uno Platform applications for the desktop outside of the datasync service.

!!! info Tested platforms
    CI builds the configured targets and checks iOS simulator startup; that does not validate physical devices.

### Minimum OS versions and tooling

The sample sets the minimum OS version it runs on (`SupportedOSPlatformVersion`) explicitly in `TodoApp.Uno.csproj`, rather than relying on the Uno SDK defaults:

| Platform | Minimum version | Notes |
|----------|-----------------|-------|
| iOS | 18.0 | The same value is used by the MAUI and Avalonia samples. |
| Android | 7.0 (API 24) | The same value is used by the MAUI and Avalonia samples. |

The minimum OS version is separate from the SDK you build with.  To build the mobile heads you need:

* **iOS**: a Mac with Xcode 27.2 and the `ios` workload (workload set 11.0.101.1).  This is the combination used by the sample build in CI.
* **Android**: the `android` workload, JDK 21, and the Android SDK (installed with Android Studio or Visual Studio) with the Android API 37.2 platform for `net11.0-android`.

!!! info WASM0001 warning on the browserwasm head
    When building the `browserwasm` head, you may see a `WASM0001` warning about native varargs
    functions (`sqlite3_config`/`sqlite3_db_config`) in the bundled SQLite provider.  This is
    harmless diagnostic noise from the WebAssembly SDK's native-interop check - the sample's
    actual SQLite usage never calls those functions directly - and is already suppressed for
    this sample's `.csproj`.  See the [Blazor WASM support](../../in-depth/client/advanced/blazor-wasm.md#suppress-the-wasm0001-warning)
    page for more detail on why this warning occurs and how to suppress it in your own project.

## Deploy a datasync server to Azure

Before you begin adjusting the application for offline usage, you must [deploy a datasync service](./server.md).  Make a note of the URI of the service before continuing.

## Update the application for datasync operations

All the changes are isolated to the `Database/AppDbContext.cs` file in the `TodoApp.Uno` project.

1. Change the definition of the class so that it inherits from `OfflineDbContext`:

        public class AppDbContext(DbContextOptions<AppDbContext> options) : OfflineDbContext(options)
        {
          // Rest of the class
        }

2. Add the `OnDatasyncInitialization()` method:

        protected override void OnDatasyncInitialization(DatasyncOfflineOptionsBuilder optionsBuilder)
        {
            HttpClientOptions clientOptions = new()
            {
                Endpoint = new Uri("https://YOURSITEHERE.azurewebsites.net/"),
                HttpPipeline = [new LoggingHandler()]
            };
            _ = optionsBuilder.UseHttpClientOptions(clientOptions);
        }

   Replace the Endpoint with the URI of your datasync service.

3. Update the `SynchronizeAsync()` method.

   The `SynchronizeAsync()` method is used by the application to synchronize data to and from the datasync service.  It is called primarily from the `MainViewModel` which drives the UI interactions for the main list.

        public async Task SynchronizeAsync(CancellationToken cancellationToken = default)
        {
            PushResult pushResult = await this.PushAsync(cancellationToken);
            if (!pushResult.IsSuccessful)
            {
                throw new ApplicationException($"Push failed: {pushResult.FailedRequests.FirstOrDefault().Value.ReasonPhrase}");
            }

            PullResult pullResult = await this.PullAsync(cancellationToken);
            if (!pullResult.IsSuccessful)
            {
                throw new ApplicationException($"Pull failed: {pullResult.FailedRequests.FirstOrDefault().Value.ReasonPhrase}");
            }
        }

You can now re-run your application. Watch the console logs to show the interactions with the datasync service.  Press the refresh button to synchronize data with the cloud.  When you restart the application, your changes will automatically populate the database again.

!!! tip
    The first synchronization can take a while because of the cold-start of the service.  Watch the debug output to see the synchronization happening.

Obviously, you will want to do much more in a "real world" application, including proper error handling, authentication, and using a Sqlite file instead of an in-memory database.  This example shows off the minimum required to add datasync services to an application.
