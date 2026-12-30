# Compiler diagnostics

The Datasync Community Toolkit uses `DATASYNCxxxx` diagnostic IDs for compile-time diagnostics such as `[Experimental]` preview APIs.

## Diagnostic ID registry

Diagnostic IDs are assigned sequentially starting at `DATASYNC0001` and are **never reused**, even after a preview API graduates to stable or is removed.  When retiring a diagnostic, keep its entry in this table and update its status rather than deleting or reassigning the ID.

| ID | Category | Status | Summary |
| --- | --- | --- | --- |
| [`DATASYNC0001`](#datasync0001) | Experimental | Active | `AllowSavesDuringPull` is a preview API (`PullOptions.AllowSavesDuringPull`, `PullRequestBuilder.AllowSavesDuringPull(bool)`). |

## Diagnostic details

### DATASYNC0001

* **Category:** Experimental (`[Experimental("DATASYNC0001")]`)
* **Status:** Active
* **Affected APIs:**
  * `CommunityToolkit.Datasync.Client.Offline.PullOptions.AllowSavesDuringPull`
  * `CommunityToolkit.Datasync.Client.Offline.PullRequestBuilder.AllowSavesDuringPull(bool)`

#### What it means

You are referencing the preview `AllowSavesDuringPull` option, which allows other `OfflineDbContext` instances to save changes while a pull is waiting on remote service requests.  Because this feature is still in preview, its behavior or API surface may change before it graduates to stable.  See [Saving changes during a pull (preview)](in-depth/client/index.md#saving-changes-during-a-pull-preview) for full details and limitations.

#### How to avoid it

If you do not need concurrent saves while a pull is running, omit `AllowSavesDuringPull` (it defaults to `false`).  Without it, saves on other contexts wait until the running pull completes and no suppression is required.

#### How to opt in

If you have reviewed the preview limitations and want to opt in, suppress `DATASYNC0001` at the call site:

```csharp
#pragma warning disable DATASYNC0001
PullResult pullResult = await context.PullAsync(new PullOptions { AllowSavesDuringPull = true });
#pragma warning restore DATASYNC0001
```

Or suppress it project-wide in your `.csproj` file:

```xml
<PropertyGroup>
  <NoWarn>$(NoWarn);DATASYNC0001</NoWarn>
</PropertyGroup>
```
