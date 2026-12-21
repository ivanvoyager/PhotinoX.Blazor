using System.Globalization;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;

namespace SmokeTests;

internal static class Program
{
    private static string s_logPath = string.Empty;
    private static int s_failed;
    private static int s_runReturned;
    private static int s_appDisposeStarted;
    private static readonly List<string> s_disposalOrder = [];

    public static TaskCompletionSource ReadyForClose { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static bool Failed => Volatile.Read(ref s_failed) != 0;

    public static bool RunReturned => Volatile.Read(ref s_runReturned) != 0;

    public static bool AppDisposeStarted => Volatile.Read(ref s_appDisposeStarted) != 0;

    public static void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        Console.WriteLine(line);
        File.AppendAllText(s_logPath, line + Environment.NewLine);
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

        if (scenario is not ("basic" or "async-dispose"))
        {
            Console.Error.WriteLine($"Unknown scenario: {scenario}");
            return 2;
        }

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

        var builder = PhotinoBlazorApp.CreateBuilder(args);
        if (string.Equals(scenario, "async-dispose", StringComparison.Ordinal))
            builder.RootComponents.Add<AsyncDisposeApp>("app");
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

        var finalExit = Failed ? 1 : exitCode;
        Log($"Smoke exit={finalExit}");
        return finalExit;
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
