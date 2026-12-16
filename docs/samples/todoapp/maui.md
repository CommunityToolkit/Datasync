# TodoApp client for MAUI

See the [.NET 11 sample prerequisites](prerequisites.md).

The MAUI sample has been tested on Android and Windows (WinUI3) platforms.  However, it should work on all supported (non-browser) platforms.

## Run the application first

The MAUI sample uses an in-memory Sqlite store for storing its data.  To run the application locally:

* [Configure Visual Studio for MAUI development](https://learn.microsoft.com/dotnet/maui/get-started/installation).
* Open `samples/todoapp/Samples.TodoApp.sln` in Visual Studio.
* In the Solution Explorer, right-click the `TodoApp.MAUI` project, then select **Set as Startup Project**.
* Select a target (in the top bar), then press F5 to run the application.

The application should run on Android, iOS, and Windows.  Each platform needs slightly different setup.  Read the MAUI documentation for more information.

!!! info Tested platforms
    CI builds the configured targets and checks iOS simulator startup; that does not validate physical devices.

### Minimum OS versions and tooling

The sample sets the minimum OS version it runs on (`SupportedOSPlatformVersion`) in `TodoApp.MAUI.csproj`:

| Platform | Minimum version | Notes |
|----------|-----------------|-------|
| iOS | 18.0 | The same value is used by the Avalonia and Uno samples.  .NET MAUI on .NET 11 requires iOS 15.0 and later. |
| Android | 7.0 (API 24) | The same value is used by the Avalonia and Uno samples.  .NET 11 raises the .NET MAUI minimum to API 24. |
| Windows | 10.0.17763.0 (Windows 10 1809) | The Windows App SDK minimum. |

The minimum OS version is separate from the SDK you build with.  To build the sample you need:

* **iOS**: a Mac with Xcode 27.2 and the `maui-ios` workload (workload set 11.0.101.1).  This is the combination used by the sample build in CI.
* **Android**: the `maui-android` workload, JDK 21, and the Android SDK (installed with Android Studio or Visual Studio) with the Android API 37.2 platform for `net11.0-android`.

!!! tip
    The minimum OS version is a sample choice.  If your application needs to support older devices, lower the values in the project file (down to the .NET MAUI minimums).

## Deploy a datasync server to Azure

Before you begin adjusting the application for offline usage, you must [deploy a datasync service](./server.md).  Make a note of the URI of the service before continuing.

## Update the application for datasync operations

All the changes are isolated to the `Models/AppDbContext.cs` file.  You can change the definition of `OFFLINE_SYNC_ENABLED` at the top of the file to make all the changes.  

    #define OFFLINE_SYNC_ENABLED

The following changes are made to the database context:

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
