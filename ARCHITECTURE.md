# PhotinoX.Blazor architecture

This document describes the managed architecture of PhotinoX.Blazor for contributors and advanced users. For the user-facing API, builder examples, configuration, and platform requirements see the [README](README.md).

## Goals and scope

- Host standard Blazor applications in native PhotinoX windows without a web server or a bundled browser runtime: Windows uses WebView2, macOS uses WKWebView, Linux uses WebKitGTK 4.1.
- Build on `PhotinoX.App` and `PhotinoX` instead of duplicating application composition, configuration, logging, dependency injection, and native lifetime services.
- Give every native window its own Blazor renderer, root components, synchronization context, service scope, and resource pipeline, so multiple Blazor windows do not share renderer-specific state.
- Use one application custom scheme (`app://localhost/` by default) on all supported platforms rather than a platform-specific HTTP workaround on Windows.
- Keep lifecycle, shutdown, resource resolution, and threading behavior explicit and testable; do not document guarantees that are not covered by the implementation and tests.

`PhotinoX.Blazor` does not implement Blazor's renderer, component model, or JS interop protocol itself. `PhotinoWebViewManager` derives from `Microsoft.AspNetCore.Components.WebView.WebViewManager`, which owns the renderer and the Blazor WebView IPC protocol. PhotinoX.Blazor supplies the Photino window transport (navigation, resource serving, outgoing and incoming messages) plus a window-specific dispatcher and synchronization context.

## Layers

```text
PhotinoX.Blazor public API
    ├── PhotinoBlazorApp / PhotinoBlazorAppBuilder
    ├── PhotinoBlazorWindow / PhotinoBlazorOptions / RootComponentsCollection
    └── PhotinoHttpHandler / IPhotinoWebResourceHandler
        ↓
PhotinoX.Blazor internals
    ├── PhotinoWebViewManager (WebViewManager transport)
    ├── PhotinoSynchronizationContext / PhotinoBlazorDispatcher / PhotinoUiDispatcher
    ├── PhotinoWindowServiceProvider / PhotinoWindowContext
    └── PhotinoWindowResourceHandler / PhotinoHttpMessageHandlerProvider / NonDisposingHttpMessageHandler
        ↓
PhotinoX.App (PhotinoApp / PhotinoAppBuilder / PhotinoEnvironment / configuration / logging / DI)
        ↓
PhotinoX (PhotinoApplication / PhotinoDispatcher / PhotinoSynchronizationContext / PhotinoWindow)
        ↓
PhotinoX.Native
        ↓
OS-native WebView
    ├── Windows: WebView2
    ├── macOS: WKWebView
    └── Linux: WebKitGTK 4.1
```

`PhotinoBlazorApp` is a Blazor facade over `PhotinoApp`. Services, configuration, environment information, logging, application initialization, and the underlying `PhotinoApplication` belong to `PhotinoX.App` and `PhotinoX`.

## Hosting architecture

### Builder and service registration

`PhotinoBlazorAppExtensions.CreateBuilder(...)` composes the application in this order:

1. `PhotinoApp.CreateBuilder(options, useDefaults)` creates the `PhotinoX.App` builder with configuration, environment, logging, and optional application initialization services.
2. `AddBlazorDesktop()` registers the Blazor-specific services:
   - `PhotinoBlazorOptions` bound from `PhotinoX:Blazor`, with validation on start: `AppBaseUri` must be absolute, use a custom scheme (not `http`, `https`, or `file`), end with `/`, and contain no query or fragment; `HostPage` must not be empty; `RendererDisposeTimeout` must be positive or `Timeout.InfiniteTimeSpan`.
   - A default singleton `IFileProvider` backed by `PhysicalFileProvider(PhotinoEnvironment.WebRootPath)`.
   - Window-scoped services via `AddPhotinoWindowServices()`.
   - Blazor WebView services via `AddBlazorWebView()`.
3. A singleton `PhotinoBlazorAppState` is registered in the root container.
4. A `PhotinoAppBuilder.ConfigureBeforeDispose` hook invokes `PhotinoBlazorAppState.BeforeDispose` and disposes Blazor windows if the underlying `PhotinoApp` is disposed through a path other than `PhotinoBlazorApp.Dispose/DisposeAsync` (for example during failed-build cleanup).
5. `PhotinoApplication.ShutdownMode` is set to `OnMainWindowClose`; user `ConfigureApplication` callbacks run afterward and can override it.

`UseFileProvider(...)` replaces the `IFileProvider` singleton descriptor. `ConfigureBlazor(...)` applies `PhotinoBlazorOptions`. Custom containers are supported through `ConfigureContainer(IServiceProviderFactory<TBuilder>, ...)`; the configured root provider is used for application services and as the foundation for per-window scopes.

`PhotinoBlazorAppBuilder.Build()` validates that at least one root component is configured and that root components are valid before building `PhotinoApp`. After `PhotinoAppBuilder.Build()` creates the root services and `PhotinoApplication`, the builder resolves `IOptions<PhotinoBlazorOptions>` to force option validation, creates `PhotinoBlazorApp`, publishes it in `PhotinoBlazorAppState`, initializes the main window, and registers the before-dispose callback in `PhotinoBlazorAppState` only after successful initialization. If initialization fails, the partially built `PhotinoApp` is disposed and the before-dispose callback is never registered.

### Per-window service scope and DI

`PhotinoWindowServiceProvider` is the service provider used by the Blazor renderer for one window. It implements `IKeyedServiceProvider`, `IServiceScopeFactory`, `IServiceScope`, and `IAsyncDisposable`:

- Construction creates one underlying `IServiceScope` in the root container.
- `GetService` returns the provider itself for `IServiceProvider` and `IServiceScopeFactory`; all other requests delegate to the underlying scope.
- Keyed resolution delegates to the underlying scope when it implements `IKeyedServiceProvider`; keyed requests with a null key fall back to `GetService`.
- `CreateScope()` creates a nested `PhotinoWindowServiceProvider` that shares the scope factory, resource handler, and base URI, so nested scopes inherit the window's `HttpClient` and resource handler binding.
- `Dispose()` and `DisposeAsync()` dispose the underlying scope.

Each window scope has a scoped `PhotinoWindowContext` holding the window's `IPhotinoWebResourceHandler` reference and `AppBaseUri`. `PhotinoWindowServiceProvider` configures it immediately after creating the scope; if context configuration fails, the scope is disposed and the exception is rethrown, leaving no half-configured scope behind.

`AddPhotinoWindowServices()` registers:

- `PhotinoWindowContext` (scoped, `TryAddScoped`).
- `PhotinoHttpMessageHandlerProvider` (singleton, `TryAddSingleton`) owning one shared `SocketsHttpHandler` with `PooledConnectionLifetime = 15 minutes`.
- `IPhotinoWebResourceHandler` (scoped, `TryAddScoped`) resolved from `PhotinoWindowContext.ResourceHandler`.
- `HttpClient` (scoped, `TryAddScoped`) with `BaseAddress = context.AppBaseUri` and handler chain `PhotinoHttpHandler(resourceHandler, NonDisposingHttpMessageHandler(shared SocketsHttpHandler))`. User registrations take priority because the built-in registration uses `TryAddScoped`.

The ownership chain is deliberate:

- The scoped `HttpClient` is created with `disposeHandler: true`, so disposing the scope disposes `PhotinoHttpHandler`.
- `PhotinoHttpHandler` owns its `InnerHandler` (documented on the public type).
- `NonDisposingHttpMessageHandler` wraps the shared `SocketsHttpHandler` through an `HttpMessageInvoker(..., disposeHandler: false)`, so disposing one window's `HttpClient` never disposes the application-wide pooled handler.
- `PhotinoHttpMessageHandlerProvider` disposes the shared `SocketsHttpHandler` when the root container is disposed.

`PhotinoWindowResourceHandler` is a stable internal `IPhotinoWebResourceHandler` reference for a window under construction. The window service provider and its scoped `HttpClient` need a handler before the owning `PhotinoBlazorWindow` and its WebView manager exist. The handler is bound (`Handler = window`) after the window is created; until then it returns `null`. Because the public window is returned only after binding, code that resolves the window-scoped `HttpClient` sees the attached window.

### Window creation order

`PhotinoBlazorApp.CreateWindowCore(...)` creates one Blazor window in this order:

1. Create `PhotinoWindow`: a root window for the main window, or `new PhotinoWindow(parent)` for a secondary window.
2. Apply native window settings: built-in main-window defaults, `PhotinoAppSettings`, then the caller's `configure` delegate. Named configurations are applied through `ApplyWindowSettings`; secondary windows without a name apply `WindowDefaults`.
3. Create `RootComponentsCollection`; the main window shares the builder's `JSComponentConfigurationStore`, while a secondary window creates its own store.
4. Create a window `PhotinoSynchronizationContext` and `PhotinoBlazorDispatcher`.
5. Create `PhotinoWindowResourceHandler`, resolve `IOptions<PhotinoBlazorOptions>`, and create `PhotinoWindowServiceProvider` (which creates and configures the service scope).
6. Create `PhotinoWebViewManager` with the window, window service provider, dispatcher, file provider, JS component store, and options. Its constructor subscribes to native window events and starts the message pumps.
7. Create `PhotinoBlazorWindow`, which subscribes to `NavigationStarting` and `NewWindowRequested`.
8. Bind `resourceHandler.Handler` to the window and register the native custom-scheme handler `window.RegisterCustomSchemeHandler(options.Value.AppBaseUri.Scheme, window.HandleWebRequest)`.
9. Add the window to the application's tracked window list under the tracking lock. If application window disposal has already started, the new window is disposed immediately and `ObjectDisposedException` is thrown.
10. Register the native `Closed` handler to start window disposal.

The native window is not initialized during creation; initialization happens in `PhotinoBlazorApp.Run()` (main window) or `PhotinoBlazorWindow.Show()` (secondary windows). If any step throws, `CleanupFailedWindowCreation` disposes the partially created Blazor window, or the WebView manager and window scope when the wrapper did not exist yet, and removes the window from tracking. Native resources are not disposed at this point because `PhotinoWindow` has no initialized native resources before `Initialize`.

### Per-window isolation

Each `PhotinoBlazorWindow` owns:

- The native `PhotinoWindow`.
- Its `PhotinoWebViewManager` (renderer transport, message pumps, resource resolution).
- Its `RootComponentsCollection` and `JSComponentConfigurationStore` (main window shares the builder's store; secondary windows have their own).
- Its `PhotinoSynchronizationContext`, `PhotinoBlazorDispatcher`, and per-window synchronization state.
- Its `PhotinoWindowServiceProvider` scope and `PhotinoWindowContext`.
- Its `PhotinoWindowResourceHandler` and `HttpClient` instance.
- Its `UrlLoading` event and native navigation handlers.

Application-level configuration, logging, singleton services, the root `IFileProvider`, and the native application lifetime are shared through `PhotinoApp`/`PhotinoApplication`. `PhotinoBlazorApp` tracks Blazor windows in a lock-protected list and exposes the main window; no renderer state is shared between windows.

## Renderer lifecycle

### Starting content

`PhotinoBlazorWindow.Start()` starts the Blazor content without initializing the native window:

1. Throw `ObjectDisposedException` if the window has started disposal.
2. Return immediately if already started (`_isStarted`).
3. Require at least one root component; otherwise throw `InvalidOperationException`.
4. Attach root components through `WebViewManager.Dispatcher.InvokeAsync(() => WebViewManager.AddRootComponentAsync(...))`. Root components are validated before the first attach, including duplicate selector rejection; attachment is cached so repeated `Start()` calls do not attach duplicates. If attachment throws, the cache and `_isStarted` are reset.
5. Resolve the startup URL: a null/whitespace `PhotinoWindow.StartUrl` defaults to `/`. The URI is resolved against `AppBaseUri`, recorded as the one-time startup URI, and navigation is started through `WebViewManager.Navigate(...)`. `NavigateCore` forwards the absolute URI to `PhotinoWindow.Load(...)`.
6. A debug assertion verifies that starting content did not initialize the native window.

`PhotinoBlazorWindow.Show()` calls `Start()` and then `Window.Show()`. `PhotinoBlazorApp.Run()` verifies the main-thread requirement, calls `MainBlazorWindow.Start()`, and delegates to `PhotinoApp.Run(MainBlazorWindow.Window)`, which calls `PhotinoApplication.Run(...)`. On Windows the underlying application can run the loop on an STA thread; on macOS and Linux `Run()` must be called on the process main thread. `Run()` does not dispose the application after the loop exits.

Root components are static configuration: they should be configured before `Show()`. The collection also implements `IJSComponentConfiguration` and is shared with the renderer at construction. Dynamic `Add`/`Remove`/`Clear` of root components after startup is not implemented.

### Renderer transport and disposal

The base `WebViewManager` owns the Blazor renderer and JS interop IPC. `PhotinoWebViewManager` overrides the transport hooks:

- `NavigateCore(Uri)` loads the absolute URI in the native window.
- `SendMessage(string)` writes renderer messages into the outgoing message channel; it throws `JSDisconnectedException` when the message pumps are stopped, the native window is closed, or the channel no longer accepts writes.
- `MessageReceived(uri, message)` from the base pipeline is invoked by the incoming message pump with the native window's top-level URI.
- `DisposeAsyncCore()` stops the message pumps, disposes the base WebView manager with a configurable timeout, waits for both pumps, and disposes the pump cancellation source.

Renderer disposal is bounded by `PhotinoBlazorOptions.RendererDisposeTimeout` (5 seconds by default; `Timeout.InfiniteTimeSpan` waits for the renderer without a time limit). `DisposeAsyncCoreWithTimeout()` waits for `base.DisposeAsyncCore().AsTask()` and a timeout task. If the base disposal finishes first, the timeout is cancelled and the base task is awaited normally. If the timeout wins, a warning is written, disposal continues, and a continuation observes a late fault (logging it unless it is an expected shutdown exception). This means disposal does not block indefinitely on a stuck renderer, but a timed-out renderer may still complete or fail after `DisposeAsyncCore()` returns.

`IsExpectedWebViewShutdownException` treats the following as expected shutdown behavior: `JSDisconnectedException`, `OperationCanceledException` whose token matches the WebView manager's cancellation token, and `AggregateException` whose inner exceptions are all expected. This matters because components may still issue JS interop while the renderer is being disposed after the message pumps have stopped.

## Synchronization contexts and dispatchers

PhotinoX.Blazor involves two different synchronization contexts with different responsibilities. They are not interchangeable.

| Context | Owner | Scope | Purpose |
|---|---|---|---|
| `Photino.NET.PhotinoSynchronizationContext` | `PhotinoX` | One native application run generation | Application-level context installed on the dispatcher thread by `PhotinoApplication.Run()`; keeps `await` continuations from Photino callbacks on the dispatcher thread. |
| `Photino.Blazor.PhotinoSynchronizationContext` | `PhotinoX.Blazor` | One Blazor window/renderer | Serializes Blazor renderer work items, flows and restores `ExecutionContext`, and exposes itself as `SynchronizationContext.Current` while component work executes. |

### Application-level context

`PhotinoApplication.Run()` installs the public `Photino.NET.PhotinoSynchronizationContext` on the dispatcher thread for the duration of the run and restores the previous context when the loop exits. The context is bound to the native run generation returned by the prepared-run entry:

- `Post` and `Send` are accepted only while that run is preparing or active and not shutting down; otherwise they throw `InvalidOperationException`.
- `CreateCopy()` preserves the same run generation, so a captured copy targets the original run rather than a later one.
- `Post` and `Send` forward to prepared dispatcher entries. The context keeps no queue of its own.
- Callback code awaiting inside Photino callbacks (startup, window events, dispatched work) sees this context as current and resumes on the dispatcher thread.

The full application-level contract is described in the [PhotinoX architecture](https://github.com/ivanvoyager/PhotinoX/blob/master/ARCHITECTURE.md#threading-and-synchronization).

### Blazor renderer context

Each Blazor window creates its own `Photino.Blazor.PhotinoSynchronizationContext` over an `IPhotinoUiDispatcher` adapter (`PhotinoUiDispatcher`) around the application's `PhotinoDispatcher`. `PhotinoBlazorDispatcher` (a `Microsoft.AspNetCore.Components.Dispatcher`) wraps that context and is passed to `WebViewManager`.

Behavior of the Blazor synchronization context:

- **Serialization.** `_state.Task` forms an ordered task chain under `_state.Lock`. `Post` always queues asynchronously (`TaskContinuationOptions.RunContinuationsAsynchronously`). `Send` captures the calling execution context, waits for the preceding chain, then executes synchronously. `InvokeAsync` overloads execute inline when the chain is idle and enqueue otherwise. Exceptions are captured into `Task` completions.
- **Execution context preservation.** Each queued work item captures `ExecutionContext` (unless flow is suppressed) and restores it around the callback; component `AsyncLocal<T>` values and `CultureInfo` flow across `Task.Yield` and other continuations.
- **`SynchronizationContext.Current`.** `ExecuteSynchronouslyCore` sets the Blazor context as current while the callback runs and restores the previous context in `finally`. Component code therefore sees the Blazor synchronization context, not the application-level `PhotinoSynchronizationContext`.
- **Marshaling to the UI thread.** When the context is not already on the dispatcher thread (`IPhotinoUiDispatcher.CheckAccess()` is false), `TryInvoke` schedules the execution through the application `PhotinoDispatcher`. If dispatch is available, the callback runs on the dispatcher thread. If `TryInvoke` returns `false` (before native dispatch is available or after native dispatch has been disabled during shutdown), the context executes the callback directly on the current thread. This fallback preserves ordering and `ExecutionContext`, but it does not guarantee UI-thread affinity.
- **`CreateCopy()`.** Returns a new `PhotinoSynchronizationContext` that shares the same `_dispatcher` and `_state`, so copies participate in the same serialized queue. It does not create an independent queue.
- **`UnhandledException`.** Background work exceptions are dispatched through the context's `UnhandledException` event; `PhotinoBlazorDispatcher` forwards it to the Blazor dispatcher's `OnUnhandledException`.

`PhotinoBlazorDispatcher.CheckAccess()` returns `SynchronizationContext.Current == _context`; it does not check the native UI thread directly. When `CheckAccess()` is true, its `InvokeAsync` overloads execute the work item inline; otherwise they call the context's `InvokeAsync`. `PhotinoUiDispatcher` exposes only `CheckAccess`, `TryInvoke(Action)`, and `TryInvoke<TState>(Action<TState>, TState)` from the application `PhotinoDispatcher`.

### How the two contexts interact

- Both contexts target the same dispatcher thread while native dispatch is available. The application context is the ambient context during native callbacks on the dispatcher thread; the Blazor context becomes current only while Blazor work items execute and is restored afterward.
- During a component callback, `SynchronizationContext.Current` is the window's `Photino.Blazor.PhotinoSynchronizationContext`. An `await` inside component code captures that context, not the application context. When the component callback returns, the previous context is restored.
- A background call through `PhotinoBlazorDispatcher` or `PhotinoSynchronizationContext.InvokeAsync` re-enters the Blazor queue and marshals through `PhotinoDispatcher`; if the application run is active, it executes on the UI thread with the calling `ExecutionContext` (for example a background `AsyncLocal` and `CultureInfo`). That background execution context does not overwrite the AsyncLocal state of an already suspended component continuation.
- Application-level code outside component work (for example a native window event handler or `PhotinoApplication` callback) sees the run-bound `Photino.NET.PhotinoSynchronizationContext`, subject to its run-generation rules.
- No custom or separate `TaskScheduler` is used. Incoming and outgoing messages go through the channel pumps described in [WebView message pump](#webview-message-pump), and Blazor work is serialized by the per-window context's task chain rather than a scheduler. Shutdown fallback is the direct execution path in the Blazor context when `IPhotinoUiDispatcher.TryInvoke` fails.

These behaviors are exercised by `PhotinoSynchronizationContextTests`, `PhotinoBlazorWindowDisposeTests`, and the cross-platform smoke harness (`AsyncLocal`/culture across `Task.Yield`, UI and background `InvokeAsync`, pending yields, and shutdown with pending operations).

## WebView message pump

Each `PhotinoWebViewManager` owns two unbounded `Channel<T>` instances:

- `_outgoingMessages`: `Channel<string>` with a single reader and multiple writers.
- `_incomingMessages`: `Channel<IncomingWebMessage>` carrying the native top-level URI and the message string.

Both channels use `AllowSynchronousContinuations = false`. Two pump tasks are started in the `PhotinoWebViewManager` constructor through `RunMessagePump(...)`:

- `ProcessOutgoingMessagesAsync` waits on the outgoing channel and sends each message with `PhotinoWindow.SendWebMessageAsync(message, cancellationToken)`. It exits on cancellation, on `InvalidOperationException` when the pumps are stopped or the window is closed, and logs other exceptions.
- `ProcessIncomingMessagesAsync` waits on the incoming channel and calls the base `MessageReceived(message.Uri, message.Message)`. It is stopped through channel completion, not a cancellation token: the comment in the implementation notes that `WaitToReadAsync` observes an already-cancelled token before a completed channel, which previously turned normal window closing into a spurious shutdown failure. Per-message exceptions are logged and do not stop the pump.

`RunMessagePump` starts the pump with `Task.Run` while suppressing `ExecutionContext` flow (unless flow is already suppressed), so the long-lived pump loops do not inherit the ambient `ExecutionContext`/synchronization context of the code that created the window.

Message flow:

1. **Renderer to WebView:** the base `WebViewManager` calls `SendMessage(message)`; `PhotinoWebViewManager` checks `AreMessagePumpsStopped` and `_window.IsClosed`, then writes to `_outgoingMessages`. The outgoing pump sends the message to the native WebView.
2. **WebView to renderer:** native `PhotinoWindow.WebMessageReceived` is handled by `WebMessageReceived`, which writes `new IncomingWebMessage(e.Message, e.Uri)` to `_incomingMessages`. The incoming pump calls the base `MessageReceived` with the native top-level URI as the message source.
3. **Stopped transport:** `SendMessage` throws `JSDisconnectedException` when the transport is no longer accepting messages. This matches the Blazor WebView contract for a disconnected WebView and is what components should expect during `DisposeAsync`/late JS interop.
4. **Closing:** the native `Closed` event calls `StopAcceptingMessages()`.

`StopAcceptingMessages()` is idempotent (`Interlocked.Exchange` on `_messagePumpsStopped`): it unsubscribes the window events, completes both channel writers to wake the pumps, and then cancels `_cts`. Completion happens before cancellation deliberately to keep shutdown orderly.

`PhotinoWebViewManager.DisposeAsyncCore()` disposes in this order:

1. `StopAcceptingMessages()`.
2. `DisposeAsyncCoreWithTimeout()` (renderer/JS interop base disposal, bounded by `RendererDisposeTimeout`). Expected WebView shutdown exceptions are ignored; other exceptions are captured for rethrowing after pump shutdown.
3. Wait for both pump tasks with `Task.WhenAll`; `OperationCanceledException` is ignored, other exceptions are logged; `_cts` is disposed in `finally`.
4. Rethrow the captured base-disposal exception, if any, after the pumps are stopped.

The message pipeline belongs to the window. There is no shared application-level message queue between windows.

## Resource resolution

### Application scheme

`PhotinoBlazorOptions.AppBaseUri` defaults to `app://localhost/` and must use a custom scheme. The scheme is registered with the native window via `RegisterCustomSchemeHandler(scheme, window.HandleWebRequest)`. On Windows this replaces the upstream HTTP workaround; all supported platforms use the same `app` scheme. `PhotinoWebViewManager.BlazorAppScheme` is `app` and its static `AppBaseUri` is `app://localhost/`.

`PhotinoWebViewManager` stores the configured base URI as `AppOriginUri`. When the native WebView requests an application URL, the registered custom-scheme callback reaches `PhotinoBlazorWindow.HandleWebRequest(...)`, which rejects the request if the window has started disposal and otherwise calls `PhotinoWebViewManager.HandleWebRequestCore(...)`.

### WebView scheme requests

`HandleWebRequestCore(string url, out string? contentType)`:

1. Parses the URL as an absolute URI; non-absolute URLs return `null`.
2. Determines whether the URL has a file extension from `uri.LocalPath` (`last '.' > last '/'`). The native callback does not tell whether the request is a top-level navigation, so extensionless URLs are treated as navigation candidates.
3. Calls the private `HandleResourceRequestCore(uri, allowFallbackOnHostPage: !hasFileExtension)`.
4. `HandleResourceRequestCore` checks ownership with `OwnsUri` and then calls `HandleOwnedResourceRequestCore(url, allowFallbackOnHostPage)`.
5. `OwnsUri(Uri requestUri, out string url)` normalizes the request with `GetLeftPart(UriPartial.Path)` (removing query and fragment) and compares it with the application origin prefix. For example, `app://localhost/index.html?cache=1#section` is normalized to `app://localhost/index.html`.
6. `HandleOwnedResourceRequestCore` calls the base `WebViewManager.TryGetResponseContent(url, allowFallbackOnHostPage, ...)`, reads the `Content-Type` header, and returns `PhotinoResourceRequestResult(statusCode, contentType, contentStream)`.
7. If the request is not owned or cannot be handled, `HandleWebRequestCore` returns `null`; otherwise it returns the result stream and content type to the native scheme handler.

Because the WebView path is used for top-level navigation and static assets, extensionless owned URLs may fall back to the host page (`allowFallbackOnHostPage: true`) so client-side Blazor routes load the host page. URLs containing a file extension do not fall back and missing files report the file provider's status instead.

`PhotinoBlazorWindow.IsDisposed` rejects new WebView requests after disposal starts. This check rejects requests started after disposal; it does not synchronize requests that are already running concurrently with disposal.

### Code-initiated requests (`HttpClient`)

`PhotinoHttpHandler` is a public `DelegatingHandler` that bridges `HttpClient` to `IPhotinoWebResourceHandler`. It receives the window-scoped resource handler (the internal `PhotinoWindowResourceHandler` when using the built-in registration) and an inner handler for non-application requests.

`SendAsync` rules:

1. Non-absolute request URIs are not intercepted; they are passed to the inner handler so `HttpClient` can resolve them against `BaseAddress`.
2. If the resource handler is the built-in `PhotinoWindowResourceHandler` (after binding) or a `PhotinoBlazorWindow`, the request goes through `SendWindowResourceRequestAsync`.
3. Otherwise the handler uses the legacy `IPhotinoWebResourceHandler.HandleWebRequest(url, out contentType)` contract: a non-null stream returns `200 OK` with `StreamContent`; `null` passes the request to the inner handler.

`SendWindowResourceRequestAsync` order and semantics:

1. **Ownership first.** `WebViewManager.OwnsUri(requestUri, out var resourceUri)` normalizes the URL (query/fragment removed). Requests outside the application origin are handled before any method or window-disposal check.
2. **External requests.** Outside the origin, only `http` and `https` are forwarded to the inner handler; other schemes return `404` because the inner `HttpClientHandler` cannot serve them.
3. **Disposed window.** An owned request for a disposed window returns `404`. The disposal check deliberately comes after ownership and external forwarding: window disposal stops serving the window's own application resources but does not break external HTTP(S) requests made through the same `HttpClient`.
4. **Methods.** Application resources are static files; only `GET` and `HEAD` are accepted. Other methods return `405 Method Not Allowed` with `Allow: GET, HEAD`. Because `System.Net.Http` classifies `Allow` as a content header, the response carries an empty `ByteArrayContent` to hold the header (RFC 9110 requires `Allow` on 405).
5. **Response lookup.** `HandleOwnedResourceRequestCore(resourceUri, allowFallbackOnHostPage: false)` is called: code-initiated `HttpClient` requests never fall back to the host page, even for extensionless SPA routes. A null result also returns `404`.
6. **Body handling.** For `GET`, the result stream becomes `StreamContent` and the status code and content type are copied to `HttpResponseMessage`. For `HEAD`, the status and headers are returned with an empty `ByteArrayContent`, and the resource stream is disposed instead of being sent.
7. **Content type.** `SetContentType` applies the value only when it parses as a valid `MediaTypeHeaderValue`.

Custom `IPhotinoWebResourceHandler` implementations registered by the application use the legacy branch in `SendAsync`, not the strict window semantics above. Registering a custom `IPhotinoWebResourceHandler` in DI does not replace the native WebView scheme handler or the built-in window-scoped `HttpClient`; applications that need custom HTTP resource behavior register their own `HttpClient` or construct `PhotinoHttpHandler` with their handler.

### `IPhotinoWebResourceHandler` contract

The public interface has one member:

```csharp
Stream? HandleWebRequest(string url, out string? contentType);
```

Contract:

- The handler can be called for any absolute request URI, including external hosts. Implementations must return `null` unless they own the requested URL.
- Ownership of the returned stream transfers to the caller, which disposes it when the response completes. Implementations must return a new stream for each request, not a shared or cached stream.
- The content type is returned through `contentType` when available.
- The built-in window handler implements this interface (`PhotinoBlazorWindow : IPhotinoWebResourceHandler`); the internal `PhotinoWindowResourceHandler` adapter delegates to the attached window.

The legacy `PhotinoHttpHandler` branch preserves this contract for custom handlers. It does not apply the built-in 404/405/HEAD/no-host-page-fallback policy to custom handlers.

## Shutdown and disposal contracts

### Application disposal

`PhotinoBlazorApp` supports synchronous `Dispose()` and asynchronous `DisposeAsync()`. Application disposal is single-flight: the first caller publishes a `TaskCompletionSource` in `_disposeCompletion` under `_lifecycleLock` and every concurrent caller receives the same task.

- The first caller starts disposal; concurrent callers receive the same task and wait for it. `DisposeAsync()` returns a `ValueTask` over the shared task. `Dispose()` waits synchronously for the shared task.
- Calling `Dispose()` or synchronously waiting for `DisposeAsync()` from a `ConfigureBeforeDispose` callback is forbidden: disposal is already in progress and would deadlock. Disposing the underlying `PhotinoApp` from a Blazor before-dispose callback is forbidden for the same reason: the `PhotinoApp` before-dispose hook calls `PhotinoBlazorApp.DisposeBlazor()`, which waits for the Blazor cleanup that is currently running the callback.
- Blazor cleanup (before-dispose callbacks, window disposal, and state reset) is also single-flight through `_blazorDisposeCompletion`. `DisposeBlazor()` runs before-dispose callbacks in registration order, awaits window disposal, and clears `PhotinoBlazorAppState.BeforeDispose` and `PhotinoBlazorAppState.App` in nested `finally` blocks; `DisposeBlazorAsync()` runs the same sequence asynchronously. A concurrent caller waits for the cleanup already in progress instead of invoking the callbacks again.
- After Blazor cleanup, `Dispose()` calls `_app.Dispose()` (synchronous `PhotinoApp` disposal) and `DisposeAsyncCore()` awaits `_app.DisposeAsync()`. `PhotinoApp` applies the same shared-completion contract, so concurrent `Dispose()`, `DisposeAsync()`, and direct underlying disposal wait for one service-provider disposal and observe the same failure. The root service provider disposes the shared `SocketsHttpHandler` and remaining root services.
- If a before-dispose callback throws, subsequent callbacks are not invoked, but Blazor windows, window scopes, and the root service provider are still disposed. The Blazor cleanup exception is published through the shared Blazor cleanup task and then through the shared application disposal task; `PhotinoBlazorAppState` is cleared in `finally`.
- The `PhotinoAppBuilder.ConfigureBeforeDispose` hook is a safety net for disposal paths that enter `PhotinoApp` directly (for example failed-build cleanup): it calls `PhotinoBlazorApp.DisposeBlazor()` while `PhotinoBlazorAppState.App` is still set. The hook either owns the Blazor cleanup or waits for cleanup already in progress, so before-dispose callbacks run once even when `PhotinoApp` is disposed directly and concurrently with `PhotinoBlazorApp.Dispose()`/`DisposeAsync()`. After cleanup has cleared the state, the hook performs no work.
- If `PhotinoBlazorAppBuilder.Build()` fails after the underlying `PhotinoApp` was created, its cleanup disposes that application and then clears the `PhotinoApplication.Current` registration through `app.Application.ResetCurrent()`, so a failed build leaves no process-wide native application behind.

`PhotinoBlazorApp.Run()` and `CreateWindow()` reject calls after disposal (`ObjectDisposedException`). `Run()` is single-flight at the application facade through `_isRunning`; it verifies the main-thread requirement, starts the main Blazor content, and delegates the loop to `PhotinoApp.Run()`/`PhotinoApplication.Run()`.

### Window disposal

`PhotinoBlazorWindow.DisposeAsyncCore()` is single-flight and returns the shared disposal task:

1. Under `_disposeLock`, if disposal has not started, publish a `TaskCompletionSource` in `_disposeCompletion` (from which `IsDisposed` is derived); otherwise return the existing task.
2. Unsubscribe `NavigationStarting` and `NewWindowRequested`.
3. Dispose the WebView manager through `InvokeWithoutSynchronizationContext(WebViewManager.DisposeAsync)`.
4. Always dispose the window service scope (`_services.DisposeAsync()`), even if renderer disposal fails. If both operations fail, preserve both exceptions in an `AggregateException`. Disposing the scope releases the scoped services and the window `HttpClient`/`PhotinoHttpHandler` without disposing the shared `SocketsHttpHandler`.
5. Complete the shared task with success or the captured failure (the single exception, or the combined `AggregateException`).

`InvokeWithoutSynchronizationContext` clears the ambient synchronization context only for the synchronous start of the WebView manager disposal and restores it in `finally`. The comment in the implementation explains why: when the closed handler triggers disposal on the dispatcher thread, the application run context is current; the framework disposal method constructs some awaits in its synchronous part, and those continuations would otherwise capture the run context and try to post to it after the native loop exits, producing an unhandled `InvalidOperationException`. The returned `ValueTask` is awaited by the caller outside this suppression so later disposal phases still observe normal async behavior.

Window disposal is triggered by both paths:

- **Native close:** the `Closed` handler registered in `CreateWindowCore` calls `StartWindowDisposal(window)`, which starts/reuses `window.DisposeAsyncCore()` and registers a continuation that removes the window from the tracking list and logs a disposal failure once when the removal succeeds.
- **Application disposal:** `DisposeWindowsAsync()` snapshots the tracked windows under the lock, starts or reuses each window's disposal task, waits for all of them with `Task.WhenAll`, then completes the shared window-disposal task. Window disposal failures are logged individually by `CompleteWindowDisposal` rather than failing the application disposal task.
- **Concurrent creation:** `DisposeWindowsAsync()` sets `_windowsDisposed` under the tracking lock. A window created after that point is disposed immediately and creation throws `ObjectDisposedException`.

Because window disposal is single-flight, a window closed by the user and concurrently observed by application disposal runs its renderer and scope disposal exactly once. If the window creation failed before the window was tracked, cleanup disposes the partial resources directly; failed cleanup errors are logged/traced and do not hide the original creation exception.

### Disposal ordering summary

1. Blazor `BeforeDispose` callbacks (application level, registration order).
2. Window disposal for tracked windows: WebView message pumps stopped, renderer/WebView manager disposed (with timeout), window service scope disposed.
3. Root service provider disposed, including shared HTTP handler and application services.

`PhotinoBlazorWindow.IsDisposed` is set at the start of window disposal; owned WebView and `HttpClient` resource requests started afterward return no content (`null` for the native scheme handler, `404` for `PhotinoHttpHandler`). External HTTP(S) requests still pass to the inner handler.

## Platform-specific behavior

- **Custom scheme:** all platforms register the configured `app` scheme through `PhotinoWindow.RegisterCustomSchemeHandler`; `PhotinoWebViewManager.NavigateCore` uses `PhotinoWindow.Load(absoluteUri)`. There is no Windows-only `http` workaround.
- **Main-thread rules:** on Windows, `PhotinoApplication.Run()` performs native initialization and runs the message loop on an STA thread when needed; `PhotinoBlazorApp.Run()` can therefore be called from an async `Main`. On macOS and Linux, `PhotinoBlazorApp.Run()` and first-time `PhotinoBlazorWindow.Show()` native initialization must run on the process main thread and throw `InvalidOperationException` before native initialization otherwise. Secondary windows should be created and shown on the application UI thread; background work can use `PhotinoBlazorApp.Dispatcher`, and ordinary native-backed window members marshal internally as described in the [PhotinoX architecture](https://github.com/ivanvoyager/PhotinoX/blob/master/ARCHITECTURE.md#cross-thread-window-and-application-api-access).
- **Configuration timing:** `ConfigureMainWindow` and `CreateWindow(..., configure: ...)` callbacks run before the Blazor WebView manager is created and must only configure the native window; this is why browser initialization parameters, WebView2 user-data folder, and security settings take effect for the Blazor WebView.
- **Window settings:** the main window applies built-in defaults and `PhotinoAppSettings.MainWindow`; secondary windows apply `WindowDefaults` or the named window section, then the caller's `configure` delegate. Window settings are applied before the WebView manager exists.
- **WebView2 attach failures:** the base PhotinoX `WebViewAttachFailed` behavior applies to Blazor windows as well; native attach details are covered in the [PhotinoX architecture](https://github.com/ivanvoyager/PhotinoX/blob/master/ARCHITECTURE.md#window-model).
- **Window operations:** `PhotinoBlazorWindow.Show()` starts Blazor content and shows the native window; `PhotinoBlazorWindow.Window` exposes the native window for title, size, DevTools, icon, and other PhotinoX window APIs. `PhotinoBlazorWindow` subscribes to native `NavigationStarting` for URL loading policy and `NewWindowRequested` for external opening.
- **URL loading policy:** the first navigation matching the recorded startup URI (ignoring fragment) bypasses `UrlLoading` exactly once. Other top-level navigations raise `UrlLoading` with a default strategy of `OpenInWebView` for URLs under `AppBaseUri` and `OpenExternally` otherwise. `OpenExternally` and `NewWindowRequested` use `PhotinoBlazorOptions.ExternalUriSchemes` (default `http`, `https`, `mailto`, case-insensitive); `target="_blank"`/`window.open(...)` requests for application URLs are ignored, and disallowed external schemes are refused and logged.
- **Navigation history and side buttons:** Blazor Router history uses the WebView engine's back/forward list; `PhotinoBlazorWindow.Window` exposes `CanGoBack`, `CanGoForward`, `GoBack()`, `GoForward()` and `CurrentUrl`, and `popstate` updates Router views. Mouse Back/Forward side buttons use the same engine history: Windows/WebView2 and macOS/WKWebView keep DOM `button = 3/4` events, while Linux/WebKitGTK GDK 8/9 are consumed by `PhotinoX.Native` without synthesizing DOM `button = 3/4`. See the [PhotinoX architecture](https://github.com/ivanvoyager/PhotinoX/blob/master/ARCHITECTURE.md#navigation-history).
- **Cross-platform smoke:** the same `app` resource flow is exercised on Windows (WebView2), macOS (WKWebView), and Linux (WebKitGTK) by [`Samples/SmokeTests`](Samples/SmokeTests/README.md), which runs the `basic` and `async-dispose` scenarios.

## Verified behavior and limits

The branch implementing these contracts is covered by the unit test suite (over 150 unit tests per target framework on `net8.0`, `net9.0`, `net10.0`, and `net11.0`) and by the real renderer smoke sample ([`Samples/SmokeTests`](Samples/SmokeTests/README.md)) on Windows, macOS, and Linux. The smoke scenarios verify component initialization, `AsyncLocal` and `CultureInfo` preservation across `Task.Yield`, UI and background `InvokeAsync`, pending async operations during shutdown, `HttpClient` resource 200/404 behavior, no host-page fallback for code-initiated `HttpClient` requests, sync and async application disposal, disposal ordering, and second-`Run()` rejection with `ObjectDisposedException`.

Known limits and non-guarantees:

- The Blazor synchronization context's fallback when `IPhotinoUiDispatcher.TryInvoke` returns `false` executes directly on the calling thread. It preserves serialization and `ExecutionContext`, but does not guarantee UI-thread affinity after native dispatch is unavailable; it is intended for completing renderer work during shutdown, not as a contract for arbitrary UI code after the native loop stops.
- A renderer disposal that exceeds `RendererDisposeTimeout` (5 seconds by default) is logged and disposal continues; a late renderer failure is logged asynchronously and does not change the already-completed disposal result.
- `PhotinoBlazorWindow.IsDisposed` rejects requests started after disposal begins; it does not synchronize requests already running concurrently with disposal.
- Dynamic root-component changes after startup are not supported; root components are fixed before `Show()`/`Run()`.
- Custom `IPhotinoWebResourceHandler` implementations retain the legacy `PhotinoHttpHandler` behavior and are responsible for their own URI filtering, stream ownership, and per-request stream creation.

## References

- [README.md](README.md) — user-facing builder, configuration, DI, static resources, multi-window, URL loading, and disposal examples.
- [PhotinoX architecture](https://github.com/ivanvoyager/PhotinoX/blob/master/ARCHITECTURE.md) — application model, dispatcher, run-bound synchronization context, window model, menus, and native runtime contracts.
- [PhotinoX.App](https://github.com/ivanvoyager/PhotinoX.App) — application composition, configuration, logging, environment, and initialization services.
