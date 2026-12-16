# Native AOT and .NET MAUI

For Datasync 11.0.0, follow the [.NET MAUI runtime and compilation guidance](https://learn.microsoft.com/dotnet/maui/deployment/runtimes-compilation) for your target. .NET 11 mobile targets use CoreCLR instead of Mono:

* Remove Mono-only properties (`UseInterpreter`, `MtouchInterpreter`, `RunAOTCompilation`, `EnableLLVM`) when retargeting to .NET 11; setting `<UseMonoRuntime>true</UseMonoRuntime>` is a build error on .NET 11.
* Default .NET 11 CoreCLR builds on iOS and Mac Catalyst run with an always-enabled CoreCLR interpreter (`DynamicCodeSupport=true`), so EF Core dynamic model creation continues to work on default builds. Compiled models and `System.Text.Json` source generation are required when opting into Native AOT (`<PublishAot>true</PublishAot>`, which does not include an interpreter and is experimental on Android in .NET 11 MAUI) or disabling `DynamicCodeSupport`.
* If you stay on Datasync 10.x with a Mono-based MAUI deployment, consult the [.NET 10 MAUI interpreter guidance](https://learn.microsoft.com/dotnet/maui/macios/interpreter?view=net-maui-10.0) for that runtime instead.

Datasync sample CI builds mobile and browser heads in `Debug` configuration with `SuppressTrimAnalysisWarnings=true` — it does **not** validate `Release` trimming, `PublishAot=true`, EF compiled models, or offline SQLite on physical devices. Validate a published build on the exact target and RID before adopting AOT. Compiled EF models and generated JSON metadata do not by themselves guarantee that all offline queries, reflection, and SQLite initialization will work under trimming or AOT.

## Compiled models

If your app uses a [compiled EF model](https://learn.microsoft.com/ef/core/performance/advanced-performance-topics#compiled-models), regenerate it with EF Core 11 whenever you update the model or provider:

1. Put the DbContext and model in a `net11.0` class library. Use a `net11.0` startup project referencing it and add `Microsoft.EntityFrameworkCore.Design` explicitly. If necessary, provide an `IDesignTimeDbContextFactory<TContext>` configured with the same provider and model options as the app.
2. Install the matching [`dotnet-ef` tool](https://learn.microsoft.com/ef/core/cli/dotnet) (for example, `dotnet tool install --global dotnet-ef --version 11.0.1`; update an existing installation instead). Generate the model:

    ```sh
    dotnet ef dbcontext optimize --context MyContext --startup-project MyStartupProject --project MyLibraryProject --output-dir Models --namespace MyLibraryProject.Models
    ```

3. Configure the context to use the generated model, for example `options.UseModel(MyContextModel.Instance)`, and test migrations, representative queries and push/pull with the release build.

If you use EF's MSBuild tasks instead of running the CLI manually, remove the obsolete `EFOptimizeContext` property. EF Core 11 uses `EFScaffoldModelStage` and `EFPrecompileQueriesStage` with `build` or `publish`; `PublishAot` enables generation during publish. See [EF Core 11 breaking changes](https://learn.microsoft.com/ef/core/what-is-new/ef-core-11.0/breaking-changes) and [EF Native AOT and precompiled queries](https://learn.microsoft.com/ef/core/performance/nativeaot-and-precompiled-queries) for tooling limits and supported query patterns.

## Source generation for System.Text.Json

Add a [source-generated JSON context](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/source-generation) with metadata for each synchronized entity and its page type. Match your service's serialization settings and preserve Datasync's date/time and spatial converters where used. For example:

```csharp
[JsonSerializable(typeof(TodoItem))]
[JsonSerializable(typeof(Page<TodoItem>))]
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    GenerationMode = JsonSourceGenerationMode.Metadata,
    Converters = [typeof(DateTimeConverter), typeof(DateTimeOffsetConverter),
                  typeof(TimeOnlyConverter), typeof(SpatialGeoJsonConverter)])]
public partial class MySerializerContext : JsonSerializerContext
{
}
```

Check the [MAUI Native AOT documentation](https://learn.microsoft.com/dotnet/maui/deployment/nativeaot) before enabling it. Review trim and AOT diagnostics and exercise both successful sync and conflict handling on the published app.

Enumerations (enum) are transmitted as strings.  If you use an enum in any of your models, add `typeof(JsonStringEnumConverter<TEnum>)` to the `Converters` list, where `TEnum` is the enum type.  Repeat this for each enum you use.  For example, if one model uses `CategoryType` and another uses `CustomerType`:

```csharp
Converters = [
    typeof(JsonStringEnumConverter<CategoryType>),
    typeof(JsonStringEnumConverter<CustomerType>),
    typeof(DateTimeConverter),
    typeof(DateTimeOffsetConverter),
    typeof(TimeOnlyConverter),
    typeof(SpatialGeoJsonConverter)
]
```

Add a `JsonSerializable` attribute for each entity stored in your `DbContext`, and register the context in `CreateMauiApp()` before any serialization occurs:

```csharp
DatasyncSerializer.JsonSerializerOptions.TypeInfoResolver = MySerializerContext.Default;
```

## Having problems?

Unfortunately, the development team does not have much experience with releasing with Native AOT, so is of limited help.  While you can [add a discussion](https://github.com/CommunityToolkit/Datasync/discussions), you will probably get more assistance in the [MAUI](https://github.com/dotnet/maui) and [Entity Framework Core](https://github.com/dotnet/efcore) projects.
