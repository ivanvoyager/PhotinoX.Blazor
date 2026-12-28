using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Photino.NET;
using PhotinoX.App;

namespace Photino.Blazor;

/// <summary>
/// Represents a Photino Blazor application.
/// </summary>
public sealed partial class PhotinoBlazorApp : IDisposable, IAsyncDisposable
{
    private readonly List<PhotinoBlazorWindow> _blazorWindows = [];
#if NET9_0_OR_GREATER
    private readonly Lock _lifecycleLock = new();
#else
    private readonly object _lifecycleLock = new();
#endif
    private TaskCompletionSource? _disposeCompletion;
    private TaskCompletionSource? _blazorDisposeCompletion;
    private Task? _windowDisposeTask;
    private PhotinoBlazorWindow? _mainBlazorWindow;
    private int _isRunning;
    private int _windowsDisposed;
    private readonly PhotinoApp _app;

    internal PhotinoBlazorApp(PhotinoApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        _app = app;
    }

    /// <summary>
    /// Gets the application's service provider.
    /// </summary>
    public IServiceProvider Services => _app.Services;

    /// <summary>
    /// Gets the application's configured configuration.
    /// </summary>
    public IConfiguration Configuration => _app.Configuration;

    /// <summary>
    /// Gets information about the application's environment.
    /// </summary>
    public PhotinoEnvironment Environment => _app.Environment;

    /// <summary>
    /// Gets the underlying Photino application.
    /// </summary>
    public PhotinoApplication Application => _app.Application;

    /// <summary>
    /// Gets the dispatcher associated with the underlying Photino application.
    /// </summary>
    public PhotinoDispatcher Dispatcher => _app.Dispatcher;

    /// <summary>
    /// Gets the main Photino Blazor window.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the main Blazor window has not been initialized yet.
    /// </exception>
    public PhotinoBlazorWindow MainBlazorWindow
    {
        get => _mainBlazorWindow ?? ThrowMainWindowNotInitialized();
        private set => _mainBlazorWindow = value;
    }

    /// <summary>
    /// Gets the native Photino window for the main Blazor window.
    /// </summary>
    public PhotinoWindow MainWindow => MainBlazorWindow.Window;

    /// <summary>
    /// Gets the underlying <see cref="PhotinoApp"/> wrapped by this Blazor application.
    /// </summary>
    internal PhotinoApp UnderlyingApp => _app;

    /// <summary>
    /// Gets the number of Blazor windows currently tracked by the application.
    /// </summary>
    internal int BlazorWindowCount
    {
        get
        {
            lock (_blazorWindows)
                return _blazorWindows.Count;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the application message loop is running.
    /// </summary>
    internal bool IsRunning => Volatile.Read(ref _isRunning) != 0;

    /// <summary>
    /// Gets a value indicating whether the application has started disposal.
    /// </summary>
    /// <remarks>
    /// This check rejects requests started after disposal; it does not synchronize requests that are
    /// already running concurrently with disposal.
    /// </remarks>
    internal bool IsDisposed => Volatile.Read(ref _disposeCompletion) is not null;

    /// <summary>
    /// Creates the main Blazor window and adds the configured root components to it.
    /// </summary>
    /// <param name="rootComponents">The root components to host in the main window.</param>
    /// <param name="configureMainWindow">An optional delegate used to configure the main window before its WebView is initialized.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="rootComponents"/> is <see langword="null"/>.</exception>
    internal void Initialize(RootComponentsCollection rootComponents, Action<PhotinoWindow>? configureMainWindow)
    {
        ArgumentNullException.ThrowIfNull(rootComponents);

        MainBlazorWindow = CreateWindowCore(
            parent: null,
            configurationName: null,
            configure: configureMainWindow,
            jsComponents: rootComponents.JSComponents);

        foreach (var component in rootComponents)
        {
            MainBlazorWindow.RootComponents.Add(new RootComponent
            {
                ComponentType = component.ComponentType,
                Selector = component.Selector,
                Parameters = component.Parameters is null
                    ? null
                    : new Dictionary<string, object?>(component.Parameters)
            });
        }
    }

    /// <summary>
    /// Creates a new Photino Blazor window.
    /// </summary>
    /// <param name="configurationName">The optional name of the window configuration to apply. If omitted, only the default window settings are applied.</param>
    /// <param name="configure">An optional delegate used to configure the window before its WebView is initialized.</param>
    /// <returns>A configured Photino Blazor window.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when the application has already been disposed.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the main window has not been initialized.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="configurationName"/> is empty or whitespace.</exception>
    /// <exception cref="KeyNotFoundException">Thrown when the specified named window configuration is not found.</exception>
    public PhotinoBlazorWindow CreateWindow(string? configurationName = null, Action<PhotinoWindow>? configure = null)
    {
        ObjectDisposedException.ThrowIf(IsDisposed || Volatile.Read(ref _windowsDisposed) != 0, this);

        if (configurationName is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(configurationName);

        return CreateWindowCore(MainWindow, configurationName, configure);
    }

    /// <summary>
    /// Creates a Blazor window with its WebView manager and window-scoped services and tracks it for disposal.
    /// </summary>
    /// <param name="parent">
    /// The window that owns the new window, or <see langword="null"/> for the main window.
    /// </param>
    /// <param name="configurationName">
    /// The optional name of the window configuration to apply to a child window. It is not used for the main
    /// window, which is configured from the main window settings instead.
    /// </param>
    /// <param name="configure">An optional delegate used to configure the window before its WebView is initialized.</param>
    /// <param name="jsComponents">
    /// The JavaScript component store to share with the main window, or <see langword="null"/> to give the new
    /// window its own store.
    /// </param>
    /// <returns>The created and tracked Blazor window.</returns>
    /// <remarks>
    /// When creation fails before the window is tracked, the partially created WebView manager and window
    /// services are released by <see cref="CleanupFailedWindowCreation"/>.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">Thrown when disposal of the windows has already started.</exception>
    /// <exception cref="KeyNotFoundException">Thrown when the named window configuration is not found.</exception>
    private PhotinoBlazorWindow CreateWindowCore(
        PhotinoWindow? parent,
        string? configurationName,
        Action<PhotinoWindow>? configure = null,
        JSComponentConfigurationStore? jsComponents = null)
    {
        PhotinoWindow? window = null;
        PhotinoBlazorWindowServiceProvider? windowServices = null;
        PhotinoWebViewManager? webViewManager = null;
        PhotinoBlazorWindow? blazorWindow = null;

        try
        {
            window = parent is null ? new PhotinoWindow() : new PhotinoWindow(parent);

            var settings = Services.GetService<IOptions<PhotinoAppSettings>>()?.Value;

            if (parent is null)
            {
                window
                    .SetTitle("PhotinoX.Blazor App")
                    .SetWidth(960)
                    .SetHeight(600)
                    .Center();

                if (settings is not null)
                    window.ApplyMainWindowSettings(settings);
            }
            else if (settings is not null)
            {
                if (configurationName is null)
                    window.ApplySettings(settings.WindowDefaults);
                else
                    window.ApplyWindowSettings(settings, configurationName);
            }

            configure?.Invoke(window);

            var rootComponents = jsComponents is null
                ? new RootComponentsCollection()
                : new RootComponentsCollection(jsComponents);

            var synchronizationContext = new PhotinoBlazorSynchronizationContext(new PhotinoUiDispatcher(Dispatcher));
            var dispatcher = new PhotinoBlazorDispatcher(synchronizationContext);

            var options = Services.GetRequiredService<IOptions<PhotinoBlazorOptions>>();
            var appBaseUri = options.Value.AppBaseUri;
            var windowBinding = new PhotinoBlazorWindowBinding(appBaseUri);
            var logger = CreateWindowLogger();

            windowServices = new PhotinoBlazorWindowServiceProvider(Services, windowBinding);
            webViewManager = new PhotinoWebViewManager(
                window,
                windowServices,
                dispatcher,
                windowServices.GetRequiredService<IFileProvider>(),
                rootComponents.JSComponents,
                options,
                logger);

            blazorWindow = new PhotinoBlazorWindow(window, webViewManager, rootComponents, windowServices, options.Value, logger);
            var createdWindow = blazorWindow;

            windowBinding.Bind(createdWindow);

            window.RegisterCustomSchemeHandler(appBaseUri.Scheme, createdWindow.HandleWebRequest);

            bool windowsDisposed;

            lock (_blazorWindows)
            {
                windowsDisposed = Volatile.Read(ref _windowsDisposed) != 0;

                if (!windowsDisposed)
                    _blazorWindows.Add(createdWindow);
            }

            if (windowsDisposed)
                createdWindow.DisposeAsyncCore().GetAwaiter().GetResult();

            ObjectDisposedException.ThrowIf(windowsDisposed, this);

            window.RegisterClosedHandler((_, _) => StartWindowDisposal(createdWindow));

            return createdWindow;
        }
        catch
        {
            CleanupFailedWindowCreation(blazorWindow, webViewManager, windowServices);
            throw;
        }
    }

    /// <summary>
    /// Creates the logger shared by a Blazor window and its WebView manager.
    /// </summary>
    /// <returns>The logger for the window, or a no-op logger when the application has no logging configured.</returns>
    private ILogger<PhotinoBlazorWindow> CreateWindowLogger()
    {
        return Services.GetService<ILoggerFactory>()?.CreateLogger<PhotinoBlazorWindow>()
            ?? NullLogger<PhotinoBlazorWindow>.Instance;
    }

    /// <summary>
    /// Releases resources created for a window that failed before it was tracked by the application.
    /// </summary>
    /// <remarks>
    /// <see cref="PhotinoWindow"/> does not own native resources before <see cref="PhotinoWindow.Initialize"/>:
    /// it only stores managed startup parameters. Cleanup therefore releases only the partially created Blazor resources.
    /// A cleanup failure is logged through the window logger category, which does not depend on the window having
    /// been created.
    /// </remarks>
    /// <param name="blazorWindow">The created Blazor window, if any.</param>
    /// <param name="webViewManager">The created WebView manager, if any.</param>
    /// <param name="windowServices">The created window service provider, if any.</param>
    private void CleanupFailedWindowCreation(
        PhotinoBlazorWindow? blazorWindow,
        PhotinoWebViewManager? webViewManager,
        PhotinoBlazorWindowServiceProvider? windowServices)
    {
        try
        {
            if (blazorWindow is not null)
            {
                try
                {
                    blazorWindow.DisposeAsyncCore().GetAwaiter().GetResult();
                }
                finally
                {
                    lock (_blazorWindows)
                        _blazorWindows.Remove(blazorWindow);
                }

                return;
            }

            try
            {
                if (webViewManager is not null)
                    webViewManager.DisposeAsync().GetAwaiter().GetResult();
            }
            finally
            {
                if (windowServices is not null)
                    windowServices.DisposeAsync().GetAwaiter().GetResult();
            }
        }
        catch (Exception ex)
        {
            CreateWindowLogger().LogError(ex, "Error cleaning up after the creation of a {TypeName} failed.", nameof(PhotinoBlazorWindow));
        }
    }

    /// <summary>
    /// Creates a new Photino Blazor window with a root component.
    /// </summary>
    /// <typeparam name="TComponent">The Blazor component type.</typeparam>
    /// <param name="selector">The CSS selector that identifies where the component is rendered in the host page.</param>
    /// <param name="parameters">Optional component parameters.</param>
    /// <param name="configurationName">The optional name of the window configuration to apply. If omitted, only the default window settings are applied.</param>
    /// <param name="configure">An optional delegate used to configure the window before its WebView is initialized.</param>
    /// <returns>A configured Photino Blazor window.</returns>
    public PhotinoBlazorWindow CreateWindow<TComponent>(string selector, IDictionary<string, object?>? parameters = null, string? configurationName = null, Action<PhotinoWindow>? configure = null) where TComponent : IComponent
    {
        return CreateWindowWithComponent(typeof(TComponent), selector, parameters, configurationName, configure);
    }

    /// <summary>
    /// Creates a new Photino Blazor window with a root component.
    /// </summary>
    /// <param name="componentType">The Blazor component type.</param>
    /// <param name="selector">The CSS selector that identifies where the component is rendered in the host page.</param>
    /// <param name="parameters">Optional component parameters.</param>
    /// <param name="configurationName">The optional name of the window configuration to apply. If omitted, only the default window settings are applied.</param>
    /// <param name="configure">An optional delegate used to configure the window before its WebView is initialized.</param>
    /// <returns>A configured Photino Blazor window.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="componentType"/> is <see langword="null"/>.</exception>
    public PhotinoBlazorWindow CreateWindow(Type componentType, string selector, IDictionary<string, object?>? parameters = null, string? configurationName = null, Action<PhotinoWindow>? configure = null)
    {
        return CreateWindowWithComponent(componentType, selector, parameters, configurationName, configure);
    }

    private PhotinoBlazorWindow CreateWindowWithComponent(
        Type componentType,
        string selector,
        IDictionary<string, object?>? parameters,
        string? configurationName,
        Action<PhotinoWindow>? configure)
    {
        var component = RootComponentsCollection.CreateComponent(componentType, selector, parameters);

        var window = CreateWindow(configurationName, configure);
        window.RootComponents.Add(component);
        return window;
    }

    /// <summary>
    /// Starts the main Blazor content, shows the main window, and runs the Photino application message loop.
    /// </summary>
    /// <remarks>
    /// <para>
    /// On Windows, the underlying Photino application runs native window initialization and the message loop
    /// on an STA thread when the calling thread is not an STA thread.
    /// On macOS and Linux, this method must be called on the process main thread; calling it from another
    /// thread throws an <see cref="InvalidOperationException"/> before native initialization.
    /// </para>
    /// <para>
    /// This method does not dispose the application after the message loop exits.
    /// The caller is responsible for disposing the application.
    /// </para>
    /// </remarks>
    /// <returns>The application exit code.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the application is already running, or when the method is called from a non-main
    /// thread on macOS or Linux.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when the application has already been disposed.
    /// </exception>
    public int Run()
    {
        TryBeginRun();

        try
        {
            PhotinoApplication.VerifyMainThread();
            MainBlazorWindow.Start();
            return _app.Run(MainBlazorWindow.Window);
        }
        finally
        {
            EndRun();
        }
    }

    /// <summary>
    /// Releases the resources used by the application, its Blazor windows, and application services.
    /// </summary>
    /// <remarks>
    /// If asynchronous disposal is already in progress, this method waits for it to complete.
    /// Blazor cleanup and underlying application disposal both run; if more than one step fails, every exception
    /// is preserved in an <see cref="AggregateException"/>.
    /// Do not call <see cref="Dispose"/> or synchronously wait for <see cref="DisposeAsync"/> from a
    /// <see cref="PhotinoBlazorAppBuilder.ConfigureBeforeDispose"/> callback: disposal is already in progress,
    /// and waiting for it from that callback would deadlock.
    /// Do not dispose the underlying <see cref="PhotinoApp"/> from that callback either: its before-dispose hook
    /// waits for the Blazor cleanup that is running the callback.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the application is running. Disposal does not change the application state in that case.
    /// </exception>
    public void Dispose()
    {
        if (!TryBeginDispose(out var completion))
        {
            completion.Task.GetAwaiter().GetResult();
            return;
        }

        List<Exception>? exceptions = null;

        try
        {
            DisposeBlazor();
        }
        catch (Exception ex)
        {
            (exceptions ??= []).Add(ex);
        }

        try
        {
            _app.Dispose();
        }
        catch (Exception ex)
        {
            (exceptions ??= []).Add(ex);
        }

        CompleteDisposal(completion, exceptions);

        completion.Task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Asynchronously releases the resources used by the application.
    /// </summary>
    /// <returns>A task that represents the asynchronous dispose operation.</returns>
    /// <remarks>
    /// Concurrent calls to this method return and await the same in-flight disposal task. If synchronous
    /// disposal is already in progress, the returned task completes when that disposal finishes.
    /// Blazor cleanup and underlying application disposal both run; if more than one step fails, every exception
    /// is preserved in an <see cref="AggregateException"/>.
    /// Do not call <see cref="Dispose"/> or synchronously wait for <see cref="DisposeAsync"/> from a
    /// <see cref="PhotinoBlazorAppBuilder.ConfigureBeforeDispose"/> callback: disposal is already in progress,
    /// and waiting for it from that callback would deadlock.
    /// Do not dispose the underlying <see cref="PhotinoApp"/> from that callback either: its before-dispose hook
    /// waits for the Blazor cleanup that is running the callback.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the application is running. Disposal does not change the application state in that case.
    /// </exception>
    public ValueTask DisposeAsync()
    {
        if (!TryBeginDispose(out var completion))
            return new ValueTask(completion.Task);

        _ = DisposeAsyncCore(completion);
        return new ValueTask(completion.Task);
    }

    /// <summary>
    /// Moves the application into the running state.
    /// </summary>
    /// <remarks>
    /// The running and disposing transitions share one lock, so starting the message loop and starting
    /// disposal are mutually exclusive: whichever transition wins first is observed by the other one.
    /// <see cref="Run"/> calls this method before touching native resources; tests use it together with
    /// <see cref="EndRun"/> to exercise lifecycle guards without starting the native message loop.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">Thrown when disposal has already started.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the application is already running.</exception>
    internal void TryBeginRun()
    {
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(IsDisposed || Volatile.Read(ref _windowsDisposed) != 0, this);
            ThrowIfAlreadyRunning();

            Volatile.Write(ref _isRunning, 1);
        }
    }

    /// <summary>
    /// Moves the application back to the idle state after the message loop exits.
    /// </summary>
    internal void EndRun()
    {
        Volatile.Write(ref _isRunning, 0);
    }

    /// <summary>
    /// Starts a single application disposal operation or returns the task of an operation already in progress.
    /// </summary>
    /// <remarks>
    /// The running check and the state transition share one lock with <see cref="TryBeginRun"/>, so disposal
    /// cannot start while the message loop is running and the message loop cannot start once disposal began.
    /// Callers that join a disposal already in progress return the shared completion before the running check
    /// is considered.
    /// </remarks>
    /// <param name="completion">
    /// The completion source of the application disposal, whether this call started it or not; its task is the
    /// shared application disposal task. The caller must complete it only when the method returns
    /// <see langword="true"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if the caller must start disposal and complete <paramref name="completion"/>;
    /// otherwise, <see langword="false"/> when disposal was already started.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the application is running and disposal has not started yet. Disposal does not change the
    /// application state in that case.
    /// </exception>
    private bool TryBeginDispose(out TaskCompletionSource completion)
    {
        lock (_lifecycleLock)
        {
            if (_disposeCompletion is not null)
            {
                completion = _disposeCompletion;
                return false;
            }

            ThrowIfDisposingWhileRunning();

            completion = _disposeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return true;
        }
    }

    /// <summary>
    /// Runs asynchronous application disposal and completes the shared disposal task.
    /// </summary>
    /// <param name="completion">The completion source published by <see cref="TryBeginDispose"/>.</param>
    private async Task DisposeAsyncCore(TaskCompletionSource completion)
    {
        List<Exception>? exceptions = null;

        try
        {
            await DisposeBlazorAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            (exceptions ??= []).Add(ex);
        }

        try
        {
            await _app.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            (exceptions ??= []).Add(ex);
        }

        CompleteDisposal(completion, exceptions);
    }

    /// <summary>
    /// Completes the application disposal with the failures collected from the disposal steps.
    /// </summary>
    /// <param name="completion">The completion source of the application disposal.</param>
    /// <param name="exceptions">
    /// The failures observed while disposing, in disposal order, or <see langword="null"/> when every step
    /// succeeded.
    /// </param>
    /// <remarks>
    /// A single failure is reported as the original exception object. Multiple failures are reported as an
    /// <see cref="AggregateException"/> that preserves each step's exception without unwrapping it.
    /// </remarks>
    private static void CompleteDisposal(TaskCompletionSource completion, List<Exception>? exceptions)
    {
        if (exceptions is null)
            completion.SetResult();
        else if (exceptions.Count == 1)
            completion.SetException(exceptions[0]);
        else
            completion.SetException(new AggregateException($"Disposing the {nameof(PhotinoBlazorApp)} failed.", exceptions));
    }

    /// <summary>
    /// Runs Blazor cleanup synchronously: before-dispose callbacks, Blazor window disposal, and state reset.
    /// </summary>
    /// <remarks>
    /// Called by <see cref="Dispose"/> and by the underlying application's before-dispose hook, so windows are
    /// released even when the underlying application is disposed directly. The first caller owns the cleanup;
    /// concurrent callers wait for it to finish instead of invoking the before-dispose callbacks again.
    /// </remarks>
    internal void DisposeBlazor()
    {
        if (!TryBeginBlazorDispose(out var completion))
        {
            completion.Task.GetAwaiter().GetResult();
            return;
        }

        _ = DisposeBlazorCoreAsync(completion);
        completion.Task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Disposes Blazor resources asynchronously: before-dispose callbacks, waiting for Blazor window disposal, and state reset.
    /// </summary>
    /// <returns>The shared task that completes when Blazor cleanup finishes.</returns>
    private ValueTask DisposeBlazorAsync()
    {
        if (!TryBeginBlazorDispose(out var completion))
            return new ValueTask(completion.Task);

        _ = DisposeBlazorCoreAsync(completion);
        return new ValueTask(completion.Task);
    }

    /// <summary>
    /// Disposes the Blazor resources owned by this caller and completes the shared cleanup task.
    /// </summary>
    /// <param name="completion">The completion source published by <see cref="TryBeginBlazorDispose"/>.</param>
    private async Task DisposeBlazorCoreAsync(TaskCompletionSource completion)
    {
        Exception? exception = null;

        try
        {
            var state = Services.GetRequiredService<PhotinoBlazorAppState>();
            try
            {
                state.BeforeDispose?.Invoke(this);
            }
            finally
            {
                try
                {
                    await DisposeWindowsAsync().ConfigureAwait(false);
                }
                finally
                {
                    state.BeforeDispose = null;
                    state.App = null;
                }
            }
        }
        catch (Exception ex)
        {
            exception = ex;
        }

        if (exception is not null)
            completion.SetException(exception);
        else
            completion.SetResult();
    }

    /// <summary>
    /// Starts a single Blazor cleanup operation or returns the completion of the cleanup already in progress.
    /// </summary>
    /// <param name="completion">
    /// The completion source of the Blazor cleanup, whether this call started it or not. The caller must complete
    /// it only when the method returns <see langword="true"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if the caller must run the cleanup and complete <paramref name="completion"/>;
    /// otherwise, <see langword="false"/> when cleanup was already started.
    /// </returns>
    private bool TryBeginBlazorDispose(out TaskCompletionSource completion)
    {
        lock (_lifecycleLock)
        {
            if (_blazorDisposeCompletion is not null)
            {
                completion = _blazorDisposeCompletion;
                return false;
            }

            completion = _blazorDisposeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return true;
        }
    }

    /// <summary>
    /// Disposes all tracked Blazor windows synchronously and waits for the shared window disposal task.
    /// </summary>
    internal void DisposeWindows()
    {
        DisposeWindowsAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Starts Blazor window disposal or returns the task of the window disposal already in progress.
    /// </summary>
    /// <returns>The shared task that completes when all tracked windows finish disposal.</returns>
    private Task DisposeWindowsAsync()
    {
        TaskCompletionSource completion;
        PhotinoBlazorWindow[] windows;

        lock (_blazorWindows)
        {
            if (_windowDisposeTask is not null)
                return _windowDisposeTask;

            Interlocked.Exchange(ref _windowsDisposed, 1);
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _windowDisposeTask = completion.Task;
            windows = [.. _blazorWindows];
        }

        _ = DisposeWindowsCoreAsync(windows, completion);
        return completion.Task;
    }

    /// <summary>
    /// Disposes the snapshot of Blazor windows outside the tracking lock and completes the shared window disposal task.
    /// </summary>
    /// <param name="windows">The tracked windows captured when window disposal started.</param>
    /// <param name="completion">The completion source published by <see cref="DisposeWindowsAsync"/>.</param>
    private async Task DisposeWindowsCoreAsync(PhotinoBlazorWindow[] windows, TaskCompletionSource completion)
    {
        try
        {
            var windowDisposeTasks = new Task[windows.Length];
            for (var i = 0; i < windows.Length; i++)
                windowDisposeTasks[i] = StartWindowDisposal(windows[i]);

            if (windowDisposeTasks.Length > 0)
            {
                try
                {
                    await Task.WhenAll(windowDisposeTasks).ConfigureAwait(false);
                }
                catch
                {
                    // Failures are logged individually when each window completes disposal.
                }

                for (var i = 0; i < windows.Length; i++)
                    CompleteWindowDisposal(windows[i], windowDisposeTasks[i]);
            }

            completion.SetResult();
        }
        catch (Exception ex)
        {
            completion.SetException(ex);
        }
    }

    /// <summary>
    /// Starts or reuses a window's in-flight disposal task and schedules its removal from the tracked window list.
    /// </summary>
    /// <param name="window">The Blazor window to dispose.</param>
    /// <returns>The window's shared disposal task.</returns>
    private Task StartWindowDisposal(PhotinoBlazorWindow window)
    {
        var disposeTask = window.DisposeAsyncCore();
        _ = disposeTask.ContinueWith(
            completed => CompleteWindowDisposal(window, completed),
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
        return disposeTask;
    }

    /// <summary>
    /// Removes a window from the tracked list when its disposal completes.
    /// </summary>
    /// <param name="window">The Blazor window whose disposal completed.</param>
    /// <param name="disposeTask">The completed window disposal task.</param>
    /// <remarks>
    /// The window logs its own disposal failure; reading the exception here only marks it as observed.
    /// </remarks>
    private void CompleteWindowDisposal(PhotinoBlazorWindow window, Task disposeTask)
    {
        lock (_blazorWindows)
            _ = _blazorWindows.Remove(window);

        _ = disposeTask.Exception;
    }
}
