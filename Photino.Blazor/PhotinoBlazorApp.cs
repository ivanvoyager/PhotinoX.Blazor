using System.Diagnostics;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Photino.NET;
using PhotinoX.App;

namespace Photino.Blazor;

/// <summary>
/// Represents a Photino Blazor application.
/// </summary>
public sealed partial class PhotinoBlazorApp : IDisposable, IAsyncDisposable
{
    private static class States
    {
        public const int NotDisposed = 0;// default value of _state
        public const int Disposing = 1;
        public const int Disposed = 2;
    }

    private readonly List<PhotinoBlazorWindow> _blazorWindows = [];
#if NET9_0_OR_GREATER
    private readonly Lock _disposeLock = new();
#else
    private readonly object _disposeLock = new();
#endif
    private Task? _disposeTask;
    private Task? _windowDisposeTask;
    private PhotinoBlazorWindow? _mainBlazorWindow;
    private int _isRunning;
    private int _state;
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
        ThrowIfDisposingOrDisposed();
        ThrowIfWindowsDisposed();

        if (configurationName is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(configurationName);

        return CreateWindowCore(MainWindow, configurationName, configure);
    }

    private PhotinoBlazorWindow CreateWindowCore(
        PhotinoWindow? parent,
        string? configurationName,
        Action<PhotinoWindow>? configure = null,
        JSComponentConfigurationStore? jsComponents = null)
    {
        PhotinoWindow? window = null;
        PhotinoWindowServiceProvider? windowServices = null;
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

            var synchronizationContext = new PhotinoSynchronizationContext(new PhotinoUiDispatcher(Dispatcher));
            var dispatcher = new PhotinoBlazorDispatcher(synchronizationContext);

            var resourceHandler = new PhotinoWindowResourceHandler();
            var options = Services.GetRequiredService<IOptions<PhotinoBlazorOptions>>();

            windowServices = new PhotinoWindowServiceProvider(Services, resourceHandler, options.Value.AppBaseUri);

            webViewManager = new PhotinoWebViewManager(
                window,
                windowServices,
                dispatcher,
                windowServices.GetRequiredService<IFileProvider>(),
                rootComponents.JSComponents,
                options);

            blazorWindow = new PhotinoBlazorWindow(window, webViewManager, rootComponents, windowServices, options.Value);
            var createdWindow = blazorWindow;

            resourceHandler.Handler = createdWindow;

            window.RegisterCustomSchemeHandler(options.Value.AppBaseUri.Scheme, createdWindow.HandleWebRequest);

            bool disposeWindow;

            lock (_blazorWindows)
            {
                disposeWindow = Volatile.Read(ref _windowsDisposed) != 0;

                if (!disposeWindow)
                    _blazorWindows.Add(createdWindow);
            }

            if (disposeWindow)
            {
                createdWindow.DisposeAsyncCore().GetAwaiter().GetResult();
                ThrowApplicationDisposed();
            }

            window.RegisterClosedHandler((_, _) => StartWindowDisposal(createdWindow));

            return createdWindow;
        }
        catch
        {
            CleanupFailedWindowCreation(window, blazorWindow, webViewManager, windowServices);
            throw;
        }
    }

    /// <summary>
    /// Releases resources created for a window that failed before it was tracked by the application.
    /// </summary>
    /// <remarks>
    /// <see cref="PhotinoWindow"/> does not own native resources before <see cref="PhotinoWindow.Initialize"/>:
    /// it only stores managed startup parameters. Cleanup therefore releases only the partially created Blazor resources.
    /// </remarks>
    /// <param name="window">The Photino window being created, if any.</param>
    /// <param name="blazorWindow">The created Blazor window, if any.</param>
    /// <param name="webViewManager">The created WebView manager, if any.</param>
    /// <param name="windowServices">The created window service provider, if any.</param>
    private void CleanupFailedWindowCreation(
        PhotinoWindow? window,
        PhotinoBlazorWindow? blazorWindow,
        PhotinoWebViewManager? webViewManager,
        PhotinoWindowServiceProvider? windowServices)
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
            var message = $"Error cleaning up failed Photino Blazor window creation: {ex}";
            if (window is not null)
                window.Log(message);
            else
                Trace.WriteLine(message);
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
        ThrowIfDisposingOrDisposed();

        if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
            ThrowApplicationAlreadyRunning();

        try
        {
            PhotinoApplication.VerifyMainThread();
            MainBlazorWindow.Start();
            return _app.Run(MainBlazorWindow.Window);
        }
        finally
        {
            Volatile.Write(ref _isRunning, 0);
        }
    }

    /// <summary>
    /// Releases the resources used by the application, its Blazor windows, and application services.
    /// </summary>
    /// <remarks>
    /// If asynchronous disposal is already in progress, this method waits for it to complete.
    /// Do not call <see cref="Dispose"/> or synchronously wait for <see cref="DisposeAsync"/> from a
    /// <see cref="PhotinoBlazorAppBuilder.ConfigureBeforeDispose"/> callback: disposal is already in progress,
    /// and waiting for it from that callback would deadlock.
    /// </remarks>
    public void Dispose()
    {
        if (!TryBeginDispose(out var completion, out var disposeTask))
        {
            disposeTask.GetAwaiter().GetResult();
            return;
        }

        Exception? exception = null;
        try
        {
            try
            {
                DisposeBlazor();
            }
            finally
            {
                _app.Dispose();
            }
        }
        catch (Exception ex)
        {
            exception = ex;
        }
        finally
        {
            Volatile.Write(ref _state, States.Disposed);
        }

        if (exception is not null)
            completion.SetException(exception);
        else
            completion.SetResult();

        disposeTask.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Asynchronously releases the resources used by the application.
    /// </summary>
    /// <returns>A task that represents the asynchronous dispose operation.</returns>
    /// <remarks>
    /// Concurrent calls to this method return and await the same in-flight disposal task. If synchronous
    /// disposal is already in progress, the returned task completes when that disposal finishes.
    /// Do not call <see cref="Dispose"/> or synchronously wait for <see cref="DisposeAsync"/> from a
    /// <see cref="PhotinoBlazorAppBuilder.ConfigureBeforeDispose"/> callback: disposal is already in progress,
    /// and waiting for it from that callback would deadlock.
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        if (!TryBeginDispose(out var completion, out var disposeTask))
            return new ValueTask(disposeTask);

        _ = DisposeAsyncCore(completion);
        return new ValueTask(disposeTask);
    }

    /// <summary>
    /// Starts a single application disposal operation or returns the task of an operation already in progress.
    /// </summary>
    /// <param name="completion">The completion source owned by the caller that starts disposal.</param>
    /// <param name="disposeTask">The shared application disposal task.</param>
    /// <returns>
    /// <see langword="true"/> if the caller must start disposal and complete <paramref name="completion"/>;
    /// otherwise, <see langword="false"/> when disposal was already started.
    /// </returns>
    private bool TryBeginDispose(out TaskCompletionSource completion, out Task disposeTask)
    {
        lock (_disposeLock)
        {
            if (_disposeTask is not null)
            {
                completion = null!;
                disposeTask = _disposeTask;
                return false;
            }

            Volatile.Write(ref _state, States.Disposing);
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            disposeTask = _disposeTask = completion.Task;
            return true;
        }
    }

    /// <summary>
    /// Runs asynchronous application disposal and completes the shared disposal task.
    /// </summary>
    /// <param name="completion">The completion source published by <see cref="TryBeginDispose"/>.</param>
    private async Task DisposeAsyncCore(TaskCompletionSource completion)
    {
        Exception? exception = null;

        try
        {
            try
            {
                await DisposeBlazorAsync().ConfigureAwait(false);
            }
            finally
            {
                await _app.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            exception = ex;
        }
        finally
        {
            Volatile.Write(ref _state, States.Disposed);
        }

        if (exception is not null)
            completion.SetException(exception);
        else
            completion.SetResult();
    }

    /// <summary>
    /// Runs Blazor cleanup synchronously: before-dispose callbacks, Blazor window disposal, and state reset.
    /// </summary>
    private void DisposeBlazor()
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
                DisposeWindows();
            }
            finally
            {
                MarkDisposed();
                state.BeforeDispose = null;
                state.App = null;
            }
        }
    }

    /// <summary>
    /// Runs Blazor cleanup asynchronously: before-dispose callbacks, waiting for Blazor window disposal, and state reset.
    /// </summary>
    private async ValueTask DisposeBlazorAsync()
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
                MarkDisposed();
                state.BeforeDispose = null;
                state.App = null;
            }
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
    /// Removes a window from the tracked list when its disposal completes and logs a disposal failure once.
    /// </summary>
    /// <param name="window">The Blazor window whose disposal completed.</param>
    /// <param name="disposeTask">The completed window disposal task.</param>
    private void CompleteWindowDisposal(PhotinoBlazorWindow window, Task disposeTask)
    {
        bool removed;
        lock (_blazorWindows)
            removed = _blazorWindows.Remove(window);

        if (removed && disposeTask.Exception is { } exception)
            window.Window.Log($"Error disposing Photino Blazor window: {exception}");
    }

    /// <summary>
    /// Marks the application as disposed without starting or waiting for disposal work.
    /// </summary>
    internal void MarkDisposed()
    {
        Volatile.Write(ref _state, States.Disposed);
    }
}