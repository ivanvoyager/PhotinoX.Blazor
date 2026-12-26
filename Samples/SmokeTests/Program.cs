using System.Globalization;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Photino.Blazor;

namespace SmokeTests;

internal static class Program
{
    private static string s_logPath = string.Empty;
    private static int s_failed;
    private static int s_runReturned;
    private static int s_appDisposeStarted;
    private static int s_failingComponentDisposeCalled;
    private static readonly object s_logGate = new();
    private static readonly List<string> s_disposalOrder = [];

    public static TaskCompletionSource ReadyForClose { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static ManualResetEventSlim ScopedDisposed { get; } = new(false);

    public static bool Failed => Volatile.Read(ref s_failed) != 0;

    public static bool RunReturned => Volatile.Read(ref s_runReturned) != 0;

    public static bool AppDisposeStarted => Volatile.Read(ref s_appDisposeStarted) != 0;

    public static bool FailingComponentDisposeCalled => Volatile.Read(ref s_failingComponentDisposeCalled) != 0;

    public static void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";

        lock (s_logGate)
        {
            Console.WriteLine(line);
            File.AppendAllText(s_logPath, line + Environment.NewLine);
        }
    }

    public static void Check(string name, bool condition, string details = "")
    {
        if (!condition)
            Interlocked.Exchange(ref s_failed, 1);

        Log($"{(condition ? "PASS" : "FAIL")} {name}{(string.IsNullOrEmpty(details) ? string.Empty : $" ({details})")}");
    }

    public static void NotifyDisposed(string name)
    {
        lock (s_disposalOrder)
            s_disposalOrder.Add(name);

        if (string.Equals(name, nameof(ScopedTracker), StringComparison.Ordinal))
            ScopedDisposed.Set();
    }

    public static void NotifyFailingComponentDispose()
    {
        Interlocked.Exchange(ref s_failingComponentDisposeCalled, 1);
    }

    public static void CheckDisposalOrder()
    {
        string[] order;
        lock (s_disposalOrder)
            order = [.. s_disposalOrder];

        var scopedIndex = Array.IndexOf(order, nameof(ScopedTracker));
        var singletonIndex = Array.IndexOf(order, nameof(SingletonTracker));
        Check(
            "ScopedTracker disposed before SingletonTracker",
            scopedIndex >= 0 && singletonIndex > scopedIndex,
            $"order={string.Join(" -> ", order)}");
    }

    [STAThread]
    private static int Main(string[] args) => RunAsync(args).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(string[] args)
    {
        var scenario = args
            .FirstOrDefault(static arg => arg.StartsWith("--scenario=", StringComparison.Ordinal))?
            .Split('=', 2)[1] ?? "basic";

        if (scenario is not ("basic" or "async-dispose" or "failing-component"))
        {
            Console.Error.WriteLine($"Unknown scenario: {scenario}");
            return 2;
        }

        var failingComponent = string.Equals(scenario, "failing-component", StringComparison.Ordinal);
        var disposeAsync = args.Any(static arg => string.Equals(arg, "--dispose=async", StringComparison.Ordinal));
        s_logPath = Path.Combine(AppContext.BaseDirectory, $"smoke-{scenario}.log");
        File.WriteAllText(s_logPath, string.Empty);

        Log($"Smoke start; scenario={scenario}; disposeAsync={disposeAsync}; apartment={Thread.CurrentThread.GetApartmentState()}; culture={CultureInfo.CurrentCulture.Name}; cwd={Environment.CurrentDirectory}");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log($"UNHANDLED: {e.ExceptionObject}");
            Interlocked.Exchange(ref s_failed, 1);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log($"UNOBSERVED TASK: {e.Exception}");
            e.SetObserved();
            Interlocked.Exchange(ref s_failed, 1);
        };

        var smokeLog = new SmokeLoggerProvider();
        var builder = PhotinoBlazorApp.CreateBuilder(args);
        builder.Logging.AddProvider(smokeLog);

        if (string.Equals(scenario, "async-dispose", StringComparison.Ordinal))
            builder.RootComponents.Add<AsyncDisposeApp>("app");
        else if (failingComponent)
            builder.RootComponents.Add<FailingDisposeApp>("app");
        else
            builder.RootComponents.Add<App>("app");

        builder.Services.AddScoped<ScopedTracker>();
        builder.Services.AddSingleton<SingletonTracker>();

        var app = builder.Build();
        int exitCode;
        try
        {
            app.MainWindow.SetTitle("PhotinoX.Blazor smoke");

            var closer = new Thread(() =>
            {
                var signaled = ReadyForClose.Task.Wait(TimeSpan.FromSeconds(20));
                if (!signaled)
                {
                    Log("TIMEOUT waiting for component; forcing shutdown");
                    Interlocked.Exchange(ref s_failed, 1);
                    app.Application.Shutdown(2, force: true);
                    return;
                }

                Thread.Sleep(150);
                try
                {
                    Log("Background closer: requesting main window Close");
                    app.MainWindow.Close();
                    Log("Background closer: Close returned");
                }
                catch (Exception ex)
                {
                    Log($"Background closer exception: {ex}");
                    Interlocked.Exchange(ref s_failed, 1);
                }
            })
            {
                IsBackground = true,
                Name = "SmokeCloser"
            };
            closer.Start();

            exitCode = app.Run();
            Interlocked.Exchange(ref s_runReturned, 1);
            Log($"Run returned exit={exitCode}");
            Check("Run returned exit code 0", exitCode == 0, $"exit={exitCode}");

            if (string.Equals(scenario, "async-dispose", StringComparison.Ordinal))
            {
                try
                {
                    var secondExit = app.Run();
                    Log($"Second Run returned exit={secondExit}");
                    Interlocked.Exchange(ref s_failed, 1);
                }
                catch (Exception ex)
                {
                    Log($"Second Run rejected: {ex.GetType().Name}: {ex.Message}");
                    Check("Second Run rejected with ObjectDisposedException", ex is ObjectDisposedException, ex.GetType().Name);
                }
            }

            if (failingComponent)
            {
                var scopedDisposedDuringWindowClose = ScopedDisposed.Wait(TimeSpan.FromSeconds(5));
                Check("ScopedTracker disposed after window close", scopedDisposedDuringWindowClose);
            }

            closer.Join(TimeSpan.FromSeconds(2));
        }
        finally
        {
            if (disposeAsync)
            {
                Interlocked.Exchange(ref s_appDisposeStarted, 1);
                Log("Calling app.DisposeAsync");
                await app.DisposeAsync();
                Log("app.DisposeAsync returned");
            }
            else
            {
                Log("Calling app.Dispose");
                app.Dispose();
                Log("app.Dispose returned");
            }

            Log("App disposed");
        }

        CheckDisposalOrder();
        CheckLogs(smokeLog, failingComponent);

        var finalExit = Failed ? 1 : exitCode;
        Log($"Smoke exit={finalExit}");
        return finalExit;
    }

    private static void CheckLogs(SmokeLoggerProvider smokeLog, bool failingComponent)
    {
        var entries = smokeLog.Entries;
        var errors = entries.Where(static entry => entry.Level == LogLevel.Error).ToList();

        Check(
            "Renderer dispose timeout not logged",
            !entries.Any(static entry => entry.Message.Contains("Timed out while disposing the Blazor renderer", StringComparison.Ordinal)));

        if (!failingComponent)
        {
            Check(
                "No error logs during lifecycle",
                errors.Count == 0,
                string.Join(" | ", errors.Select(static entry => entry.Message.ReplaceLineEndings(" "))));
            return;
        }

        Check("Failing component DisposeAsync invoked", FailingComponentDisposeCalled);
        Check(
            "Component exception notification logged",
            errors.Any(static entry =>
                entry.Message.Contains("Unhandled exception in a Blazor component", StringComparison.Ordinal) &&
                entry.Message.Contains("smoke component dispose failure", StringComparison.Ordinal)));
        Check(
            "Window disposal error logged with component exception",
            errors.Any(static entry =>
                entry.Message.Contains("Error disposing the Photino Blazor window.", StringComparison.Ordinal) &&
                entry.Exception is InvalidOperationException { Message: "smoke component dispose failure" }));
    }
}

internal sealed class ScopedTracker : IDisposable
{
    public ScopedTracker()
    {
        Program.Log("ScopedTracker constructed");
    }

    public void Dispose()
    {
        Program.Log("ScopedTracker disposed");
        Program.NotifyDisposed(nameof(ScopedTracker));
    }
}

internal sealed class SingletonTracker : IDisposable
{
    public SingletonTracker()
    {
        Program.Log("SingletonTracker constructed");
    }

    public void Dispose()
    {
        Program.Log("SingletonTracker disposed");
        Program.NotifyDisposed(nameof(SingletonTracker));
    }
}

internal sealed record SmokeLogEntry(string Category, LogLevel Level, string Message, Exception? Exception);

internal sealed class SmokeLoggerProvider : ILoggerProvider
{
    private readonly object _gate = new();
    private readonly List<SmokeLogEntry> _entries = [];

    public IReadOnlyList<SmokeLogEntry> Entries
    {
        get
        {
            lock (_gate)
                return [.. _entries];
        }
    }

    public ILogger CreateLogger(string categoryName) => new SmokeLogger(this, categoryName);

    public void Dispose()
    {
    }

    internal void Add(SmokeLogEntry entry)
    {
        lock (_gate)
            _entries.Add(entry);

        var exception = entry.Exception is null
            ? string.Empty
            : $" | {entry.Exception.GetType().Name}: {entry.Exception.Message}";

        Program.Log($"LOG {entry.Level} [{entry.Category}] {entry.Message.ReplaceLineEndings(" ")}{exception}");
    }

    private sealed class SmokeLogger(SmokeLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            provider.Add(new SmokeLogEntry(category, logLevel, formatter(state, exception), exception));
        }
    }
}
