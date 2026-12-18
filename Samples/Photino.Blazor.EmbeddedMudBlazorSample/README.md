# Embedding MudBlazor's wwwroot Content into a Self-Contained Photino .NET Application

## Overview

When building a fully self-contained .NET desktop application using PhotinoX and MudBlazor, you may encounter issues with embedding MudBlazor's static content (e.g., JavaScript, CSS) into the executable (.exe). This is due to the way MSBuild processes files during compilation.

By default, MSBuild embeds files before dependencies like MudBlazor generate their external content, leading to missing assets at runtime. To solve this, we separate concerns into two projects:

1. `Common` Project: Responsible for acquiring and storing MudBlazor's static files.
2. `Photino.Blazor.EmbeddedMudBlazorSample` Project: Embeds these files and configures the EmbeddedFileProvider to access them at runtime.

The main project also needs to embed the Blazor WebView framework assets (`_framework/blazor.webview.js` and `_framework/blazor.modules.json`) on WebView 10+, where those files are shipped as Static Web Assets instead of being embedded into `Microsoft.AspNetCore.Components.WebView.dll`.

### Step 1: Creating and Configuring the Common Project

To ensure that MudBlazor's static files are copied to the publish directory, making them available for embedding, create a separate `C# Class Library` project (e.g., `Common`) that includes MudBlazor as a dependency and ensures its files are published.

In this sample `Common` targets `net8.0`. It is built once with `dotnet publish -c Release` and its published `wwwroot` subtree is embedded by every target framework of the sample.

`Common.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk.Razor">
    <PropertyGroup>
        <TargetFramework>net8.0</TargetFramework>
        <Nullable>enable</Nullable>
        <ImplicitUsings>enable</ImplicitUsings>
        <AddRazorSupportForMvc>true</AddRazorSupportForMvc>
        <Configuration>Release</Configuration>
        <IsPublishable>true</IsPublishable>
    </PropertyGroup>

    <ItemGroup>
        <Content Include="wwwroot\**\*" CopyToPublishDirectory="Always" />
    </ItemGroup>

    <ItemGroup>
        <PackageReference Include="MudBlazor" Version="9.16.0" />
    </ItemGroup>
</Project>
```

### Step 2: Modify the Main Project to Embed the Common Project Files

The main project references the `Common` project's published assets and embeds them into the final executable. It also references `PhotinoX.Blazor` and `MudBlazor`, and ensures `Microsoft.Extensions.FileProviders.Embedded` keeps its build targets on every target framework.

`Photino.Blazor.EmbeddedMudBlazorSample.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">

  <PropertyGroup>
    <!-- The Microsoft.NET.Sdk.Web framework reference prunes Microsoft.Extensions.FileProviders.Embedded
         for net8.0/net9.0 together with its build targets, so the embedded files manifest is not generated.
         Keep the package build assets so GenerateEmbeddedFilesManifest works on every target framework. -->
    <RestoreEnablePackagePruning>false</RestoreEnablePackagePruning>
    <OutputType>Exe</OutputType>
    <Nullable>enable</Nullable>
    <ApplicationIcon>wwwroot/favicon.ico</ApplicationIcon>
    <PublishSingleFile>true</PublishSingleFile>
    <SelfContained>true</SelfContained>
    <IncludeAllContentForSelfExtract>true</IncludeAllContentForSelfExtract>
    <GenerateEmbeddedFilesManifest>true</GenerateEmbeddedFilesManifest>
    <DebugType>embedded</DebugType>
    <PublishAot>false</PublishAot>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="MudBlazor" Version="9.16.0" />
  </ItemGroup>

  <ItemGroup Condition="'$(TargetFramework)' == 'net8.0'">
    <PackageReference Include="Microsoft.Extensions.FileProviders.Embedded" Version="8.0.34" />
  </ItemGroup>

  <ItemGroup Condition="'$(TargetFramework)' == 'net9.0'">
    <PackageReference Include="Microsoft.Extensions.FileProviders.Embedded" Version="9.0.23" />
  </ItemGroup>

  <ItemGroup Condition="'$(TargetFramework)' == 'net10.0'">
    <PackageReference Include="Microsoft.Extensions.FileProviders.Embedded" Version="10.0.16" />
  </ItemGroup>

  <ItemGroup Condition="'$(TargetFramework)' == 'net11.0'">
    <PackageReference Include="Microsoft.Extensions.FileProviders.Embedded" Version="11.0.1" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\..\Photino.Blazor\PhotinoX.Blazor.csproj" />
  </ItemGroup>

  <ItemGroup Condition="$([System.String]::Copy('$(RuntimeIdentifier)').StartsWith('win'))">
    <RdXmlFile Include="rd.xml" />
    <RdXmlFile Include="Microsoft.AspNetCore.Components.Web.rd.xml" />
  </ItemGroup>

  <ItemGroup>
    <EmbeddedResource Include="wwwroot\**" />
    <!-- Common builds for net8.0 only; keep the path independent of the sample TFM. -->
    <EmbeddedResource Include="..\Common\bin\Release\net8.0\publish\**" />
    <EmbeddedResource Remove="..\Common\bin\Release\net8.0\publish\*.*" />
  </ItemGroup>

  <!-- Microsoft.AspNetCore.Components.WebView 10+ ships blazor.webview.js and blazor.modules.json
       as static web assets instead of embedding them into the WebView assembly. Include the resolved
       static web assets in the embedded files manifest so ManifestEmbeddedFileProvider can serve them
       from a self-contained executable. -->
  <Target Name="_EmbedBlazorWebViewStaticAssets"
          BeforeTargets="_CalculateEmbeddedFilesManifestInputs"
          DependsOnTargets="ResolveStaticWebAssetsInputs">
    <ItemGroup>
      <_BlazorWebViewScript Include="@(StaticWebAsset)"
          Condition="('%(StaticWebAsset.BasePath)' == '/' And '%(StaticWebAsset.RelativePath)' == '_framework/blazor.webview#[.{fingerprint}]?.js') Or ('%(StaticWebAsset.BasePath)' == '_framework' And '%(StaticWebAsset.RelativePath)' == 'blazor.webview#[.{fingerprint}]?.js')">
        <Link>wwwroot\_framework\blazor.webview.js</Link>
      </_BlazorWebViewScript>

      <_BlazorWebViewModules Include="@(StaticWebAsset)"
          Condition="'%(StaticWebAsset.BasePath)' == '/' And ('%(StaticWebAsset.RelativePath)' == '_framework/blazor.modules#[.{fingerprint}]?.json' Or '%(StaticWebAsset.RelativePath)' == '_framework/blazor#[.{fingerprint}]?.modules.json')">
        <Link>wwwroot\_framework\blazor.modules.json</Link>
      </_BlazorWebViewModules>

      <EmbeddedResource Include="@(_BlazorWebViewScript)" />
      <EmbeddedResource Include="@(_BlazorWebViewModules)" />
    </ItemGroup>
  </Target>

  <ItemGroup>
    <Content Update="wwwroot\**">
      <CopyToOutputDirectory>Always</CopyToOutputDirectory>
    </Content>
  </ItemGroup>

  <ItemGroup>
    <Folder Include="wwwroot\_content\" />
  </ItemGroup>

</Project>
```

Important details:

- `Common` is built for `net8.0` only, so the sample references `..\Common\bin\Release\net8.0\publish\**` on every target framework. Using `$(TargetFramework)` here would silently skip `_content/MudBlazor/*` for `net9.0`, `net10.0` and `net11.0`.
- `Remove="..\Common\bin\Release\net8.0\publish\*.*"` keeps only the `wwwroot` subtree from `Common`'s publish output. Files directly in the publish root (`Common.dll`, `Common.deps.json`, MudBlazor dependencies, etc.) are not needed at runtime and would otherwise be embedded at the root of the sample's embedded manifest.
- `RestoreEnablePackagePruning=false` keeps the `Microsoft.Extensions.FileProviders.Embedded` build targets. The .NET 10/11 SDK package pruning can replace the package build assets with `_._`, so the embedded files manifest (`Microsoft.Extensions.FileProviders.Embedded.Manifest.xml`) is not generated for `net8.0`/`net9.0`.
- `_EmbedBlazorWebViewStaticAssets` runs before `_CalculateEmbeddedFilesManifestInputs` and depends on `ResolveStaticWebAssetsInputs`. It selects only the exact `StaticWebAsset` entries for `blazor.webview.js` and `blazor.modules.json` and gives them fixed `Link` paths under `wwwroot\_framework\`.
- WebView 8.0.34 / 9.0.23 still embed `blazor.webview.js` and `blazor.modules.json` inside `Microsoft.AspNetCore.Components.WebView.dll`, so the target adds nothing for `net8.0`/`net9.0`. WebView 10.0.16 / 11.0.1 ship them as Static Web Assets. In Debug they are served through `staticwebassets.runtime.json`; in publish the files are copied to `wwwroot`, which `ManifestEmbeddedFileProvider` does not see unless they are embedded as above.
- Do not synthesize `blazor.modules.json`: it can contain JavaScript initializer registrations. The sample embeds the real file resolved by the Static Web Assets pipeline.

### Step 3: Configure Embedded File Provider

In `Program.cs`, configure the embedded file provider:

```csharp
var appBuilder = PhotinoBlazorApp.CreateBuilder(args);

appBuilder.UseFileProvider(_ => new ManifestEmbeddedFileProvider(typeof(Program).Assembly, "wwwroot"));
appBuilder.Services.AddMudServices();
appBuilder.RootComponents.Add<App>("app");
```

The embedded manifest generated from the project contains:

- `wwwroot/index.html`, `wwwroot/favicon.ico`, `wwwroot/photino.png`;
- `wwwroot/_content/MudBlazor/*` from the published `Common` project;
- on `net10.0`/`net11.0`, `wwwroot/_framework/blazor.webview.js` and `wwwroot/_framework/blazor.modules.json`.

### Step 4: Setting the Window Icon from Embedded Resources

Photino's `SetIconFile(string iconFile)` method expects a physical file path, but embedded resources do not exist on disk. The `SetIconFile(string resourceFileName, string resourceNamespace)` extension extracts an embedded resource from the entry assembly to a temporary file and passes the resulting path to the native window. The resource is expected at `{resourceNamespace}.wwwroot.{resourceFileName}`.

In `Program.cs`:

```csharp
var resourceNamespace = typeof(Program).Namespace!;

appBuilder.ConfigureMainWindow(window =>
{
    window
        .SetLogVerbosity(0)
        .SetIconFile("favicon.ico", resourceNamespace)
        .SetTitle("Photino.Blazor Embedded MudBlazor Sample");
});
```

No manual extraction helper is required in the application.

### Step 5: Create Build Script

`Common` must be published before the sample is built or published, so that `..\Common\bin\Release\net8.0\publish\wwwroot\_content\MudBlazor\*` exists when the sample embeds its resources.

The sample is multi-target (`net8.0`, `net9.0`, `net10.0`, `net11.0`), so `dotnet publish` requires an explicit framework: without `-f` it fails with `NETSDK1129` and does not choose a default. The helper scripts accept the framework as an argument and default to `net10.0`:

```powershell
.\publish.ps1 -Framework net10.0
```

On Windows you can also double-click `publish.cmd`; it calls `publish.ps1` from the script directory, uses `net10.0` by default, and keeps the console open so the result is visible. From a terminal:

```powershell
.\publish.cmd -Framework net11.0
```

On macOS/Linux:

```sh
./publish.sh net10.0
```

To run the commands manually:

```powershell
dotnet publish -c Release ".\Common\Common.csproj"
dotnet publish -c Release -f net10.0 ".\Photino.Blazor.EmbeddedMudBlazorSample\Photino.Blazor.EmbeddedMudBlazorSample.csproj"
```

With an explicit runtime identifier:

```powershell
dotnet publish -c Release -f net10.0 -r win-x64 ".\Photino.Blazor.EmbeddedMudBlazorSample\Photino.Blazor.EmbeddedMudBlazorSample.csproj"
```

For Debug builds and `dotnet run`, Static Web Assets are served through `staticwebassets.runtime.json` from the MudBlazor package, so publishing `Common` is only required for a self-contained embedded publish.

The published executable is self-contained: it can be copied and run without the surrounding `wwwroot` folder.

## Conclusion

By following these steps, you ensure that MudBlazor's static assets, the Blazor WebView framework assets, and application icons are correctly embedded in your self-contained Photino application.

If you encounter any issues, ensure:

- The `Common` project is built and published before embedding.
- The `EmbeddedResource` path to `Common` uses `net8.0`, matching `Common`'s target framework, on every target framework of the sample.
- The manifest XML file for embedded resources is generated (`GenerateEmbeddedFilesManifest=true` and `RestoreEnablePackagePruning=false`).
- On `net10.0`/`net11.0`, the `_EmbedBlazorWebViewStaticAssets` target embeds `blazor.webview.js` and `blazor.modules.json` into `wwwroot/_framework/`.
- The icon is embedded in the entry assembly as `{resourceNamespace}.wwwroot.favicon.ico`, matching the namespace passed to `SetIconFile("favicon.ico", resourceNamespace)`.
