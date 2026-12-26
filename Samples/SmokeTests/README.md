# SmokeTests

A small `PhotinoBlazorApp` that exercises the Blazor hosting lifecycle against a real native WebView on Windows (WebView2), macOS (WKWebView), and Linux (WebKitGTK). It complements the unit tests in `tests/PhotinoX.Blazor.Tests` with checks that require an actual renderer, window, and WebView message pump.

## Scenarios

- `basic` — component initialization and `AsyncLocal`/`CultureInfo` flow across `Task.Yield`, UI `InvokeAsync`, and background `InvokeAsync`; window-scoped `HttpClient` serving an app resource; missing file and missing SPA route returning `404` `text/plain` without host-page fallback; pending async work during window close; synchronous `Dispose()`; `ScopedTracker` disposed before `SingletonTracker`; no `Error` logs and no renderer dispose timeout during a normal close.
- `async-dispose` — `IAsyncDisposable` component with `Task.Yield()`/`Task.Delay()`; second `Run()` rejected with `ObjectDisposedException`; `DisposeAsync()` completes during application disposal; `ScopedTracker` disposed before `SingletonTracker`; no `Error` logs and no renderer dispose timeout during a normal close.
- `failing-component` — an `IAsyncDisposable` component throws in `DisposeAsync` while the window is closing: the window closes without hanging, `ScopedTracker` is released during window disposal, and the captured `ILogger` output contains the component exception notification and the window disposal error with the original `InvalidOperationException` (and no renderer dispose timeout). The scenario is expected to log errors; the app still disposes cleanly and exits with code 0.

Each check writes a `PASS`/`FAIL` line with a `Smoke exit=0` result and a per-scenario log under the output directory (`smoke-basic.log` or `smoke-async-dispose.log`).

## Run with the platform scripts

These scripts build the sample and run both scenarios, print the full output, and finish with a `Smoke result: PASS|FAIL` summary.

### Windows

```bat
run-smoke.cmd
```

Or from PowerShell directly:

```powershell
.\run-smoke.ps1
```

Options:

```powershell
.\run-smoke.ps1 -Framework net11.0 -Configuration Release
.\run-smoke.ps1 -UseLocalProjects
```

`run-smoke.cmd` forwards arguments to `run-smoke.ps1`, for example `run-smoke.cmd -Framework net11.0`.

### macOS / Linux

```bash
./run-smoke.sh
```

Options:

```bash
./run-smoke.sh --framework net11.0 --configuration Release
./run-smoke.sh --local
```

## Manual run

The sample targets the repository target frameworks (`net8.0;net9.0;net10.0;net11.0`); the scripts default to `net10.0`. Run a single scenario directly with:

```bash
dotnet run -c Release -f net10.0 --project Samples/SmokeTests/SmokeTests.csproj -- --scenario=basic
dotnet run -c Release -f net10.0 --project Samples/SmokeTests/SmokeTests.csproj -- --scenario=async-dispose --dispose=async
```

The scenario name is optional and defaults to `basic`.

When building inside the full PhotinoX workspace (with sibling `PhotinoX`, `PhotinoX.App`, and `PhotinoX.Native` repositories), pass `-p:PhotinoX_UseLocalProjects=true` (or use `-UseLocalProjects` / `--local` in the scripts) to use the local projects instead of NuGet packages. A standalone clone of the `PhotinoX.Blazor` repository works with the default NuGet dependencies.

## Requirements

- Windows: Microsoft Edge WebView2 Runtime.
- macOS: WKWebView (system WebKit).
- Linux: GTK 3, WebKitGTK 4.1, and an active graphical session (X11 or Wayland).
- A real WebView window is opened; run in an interactive desktop session. On a headless Linux runner, use a virtual display such as `xvfb-run`.

The smoke sample is a manual/automation helper and is not part of the default `dotnet test` run.
