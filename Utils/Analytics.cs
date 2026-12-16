using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BTD_Mod_Helper;
using UnityEngine;

namespace EditPlayerData.Utils;

/// <summary>
/// Anonymous usage analytics. Events are queued in memory and sent in batches to the
/// analytics Worker (see /analytics), matching the wire format its /v1/events route expects:
/// <code>
/// { "modVersion", "gameVersion", "platform", "events": [
///     { "type": "launch",  "installId", "firstRun" },
///     { "type": "feature", "category", "setting" } ] }
/// </code>
/// Only <c>launch</c> carries the install ID. Everything is fire-and-forget: failures never
/// reach the caller and never block the game thread.
/// <para>
/// Errors are reported as <c>error</c> events: <c>category</c> is the innermost mod method on the stack
/// ("Type.Method") and <c>setting</c> is the exception's type name. Messages and stack traces are never
/// sent, since they can contain file paths with the user's name in them.
/// </para>
/// </summary>
public static class Analytics
{
    private const string Endpoint = "https://epd.malcolmroalson.com/v1/events";

    private const string LaunchType = "launch";
    private const string FeatureType = "feature";
    private const string OptOutType = "opt_out";
    private const string ErrorType = "error";

    // Contents of the opt_out marker file: "pending" until the opt-out event has been delivered.
    private const string OptOutPending = "pending";
    private const string OptOutDelivered = "sent";

    // Mirrors the Worker's limits (50 events and 16 KB per request, 64 chars per field).
    private const int MaxBatchSize = 50;
    private const int MaxFieldLength = 64;
    private const int MaxQueued = 500;
    private const int MaxAttempts = 3;
    private const int AutoFlushThreshold = 20;

    // Error reporting caps, per session. Each distinct (location, exception type) is reported once, so a
    // failure that repeats every frame costs a single event, and the budget bounds the work done per exception.
    private const int MaxErrorSignatures = 25;
    private const int MaxExceptionsAnalyzed = 2000;

    // Stacks are capped so a batch stays well inside the Worker's 64 KB request limit.
    private const int MaxStackFrames = 40;
    private const int MaxStackLength = 1500;
    private const int MaxBatchChars = 40_000;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(3);

    private static readonly string AnalyticsDir = Path.Join("EditPlayerData", "analytics");
    private static readonly string InstallIdPath = Path.Join(AnalyticsDir, "install_id");
    private static readonly string OptOutPath = Path.Join(AnalyticsDir, "opt_out");

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly object Gate = new();
    private static readonly List<PendingEvent> Queue = new();

    private static Timer? _timer;
    private static bool _initialized;
    private static bool _launchSent;
    private static bool _optedOut;
    private static bool _loggedFailure;
    private static int _flushing;
    private static int _optOutSending;

    private static readonly Assembly ModAssembly = typeof(Analytics).Assembly;
    private static readonly HashSet<string> ReportedErrors = new();
    private static readonly ConditionalWeakTable<Exception, object> SeenExceptions = new();
    private static readonly object SeenMarker = new();
    private static int _exceptionsAnalyzed;

    // Reporting an error can itself throw (and be observed) on the same thread; this stops that recursing.
    [ThreadStatic] private static bool _inErrorHandler;

    private static int _shutdownStarted;
    private static volatile bool _shuttingDown;

    // The Windows console control handler must stay referenced, or the GC collects the native callback.
    private delegate bool ConsoleCtrlHandler(uint ctrlType);
    private static ConsoleCtrlHandler? _ctrlHandler;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(ConsoleCtrlHandler handler, bool add);

    private static string _installId = "";
    private static bool _firstRun;

    // Captured on the main thread in Initialize(); Unity's Application API isn't safe from the thread pool.
    private static string _gameVersion = "unknown";
    private static string _platform = "unknown";

    private sealed class PendingEvent
    {
        public string Type = "";
        public string? InstallId;
        public bool FirstRun;
        public string? Category;
        public string? Setting;
        public string? Stack;
        public int Attempts;
    }

    /// <summary>
    /// Whether events are collected and sent. Persisted as a marker file so the choice survives restarts.
    /// Switching to false discards anything queued and sends a single, contentless "opt-out" event; if that
    /// can't be delivered right away (offline, server error), it is retried on the next launch. The install ID
    /// is deleted on opt-out and never created while opted out; opting back in starts a brand new one.
    /// </summary>
    public static bool Enabled
    {
        get => !_optedOut;
        set
        {
            if (_optedOut == !value) return;
            _optedOut = !value;
            try
            {
                Directory.CreateDirectory(AnalyticsDir);
                if (_optedOut)
                {
                    lock (Gate) Queue.Clear();
                    ForgetInstallId();
                    File.WriteAllText(OptOutPath, OptOutPending);
                    _ = SendOptOutAsync();
                }
                else
                {
                    File.Delete(OptOutPath);
                    LoadInstallId();
                    _launchSent = false;
                }
            }
            catch (Exception e)
            {
                ModHelper.Error<EditPlayerData>(e);
            }
        }
    }

    /// <summary>
    /// Loads (or creates) the install ID, captures game info, and starts the periodic flush.
    /// Call once from the main thread. Safe to call repeatedly.
    /// </summary>
    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        try
        {
            Directory.CreateDirectory(AnalyticsDir);
            _optedOut = File.Exists(OptOutPath);
            if (_optedOut) ForgetInstallId();
            else LoadInstallId();

            _gameVersion = Clean(Application.version, "unknown");
            _platform = Application.productName.Contains("Epic", StringComparison.OrdinalIgnoreCase) ? "epic" : "steam";

            // The user opted out in an earlier session but the event never made it out.
            if (_optedOut && File.ReadAllText(OptOutPath).Trim() != OptOutDelivered) _ = SendOptOutAsync();

            _timer = new Timer(o => _ = FlushAsync(), null, FlushInterval, FlushInterval);
            AppDomain.CurrentDomain.FirstChanceException += OnFirstChanceException;
            RegisterExitHooks();
        }
        catch (Exception e)
        {
            ModHelper.Error<EditPlayerData>(e);
        }
    }

    /// <summary>
    /// Replaces the install ID with a new random one, severing the link to past data.
    /// </summary>
    public static void ResetInstallId()
    {
        if (_optedOut) return;

        try
        {
            if (File.Exists(InstallIdPath)) File.Delete(InstallIdPath);
            LoadInstallId();
            _launchSent = false;
        }
        catch (Exception e)
        {
            ModHelper.Error<EditPlayerData>(e);
        }
    }

    /// <summary>
    /// Records that the mod started. Only the first call per session does anything.
    /// </summary>
    public static void TrackLaunch()
    {
        if (_launchSent || string.IsNullOrEmpty(_installId)) return;
        _launchSent = true;
        Enqueue(new PendingEvent { Type = LaunchType, InstallId = _installId, FirstRun = _firstRun });
        _ = FlushAsync();
    }

    /// <summary>
    /// Records that a setting was used. Pass the setting's name only, never the value entered.
    /// </summary>
    public static void TrackFeature(string category, string setting)
    {
        if (string.IsNullOrWhiteSpace(setting)) return;
        Enqueue(new PendingEvent { Type = FeatureType, Category = Clean(category), Setting = Clean(setting) });
    }

    /// <summary>
    /// Reports an exception that was handled, with an explicit location ("Type.Method") if you have a better one
    /// than the stack gives. Only the exception's type and the location are sent, never its message.
    /// Exceptions that already passed through the mod's code are reported automatically, so this is only
    /// needed for ones that didn't. An exception is never reported twice.
    /// </summary>
    public static void TrackError(Exception e, string? location = null)
    {
        if (_optedOut) return;
        var captured = CaptureModStack();
        RecordError(e, location ?? captured?.Location ?? "unknown", captured?.Stack);
    }

    /// <summary>
    /// Sees every exception the moment it's thrown, handled or not. Il2Cpp interop swallows exceptions escaping
    /// from mod callbacks (Harmony patches, UI actions), so they never become "unhandled" and this is the only
    /// reliable place to notice them. Only exceptions thrown with mod code on the stack are reported.
    /// </summary>
    private static void OnFirstChanceException(object? sender, FirstChanceExceptionEventArgs args)
    {
        if (_optedOut || _inErrorHandler || _exceptionsAnalyzed >= MaxExceptionsAnalyzed) return;

        _inErrorHandler = true;
        try
        {
            Interlocked.Increment(ref _exceptionsAnalyzed);
            var captured = CaptureModStack();
            if (captured != null) RecordError(args.Exception, captured.Value.Location, captured.Value.Stack);
        }
        catch
        {
            // Diagnostics must never throw into the game.
        }
        finally
        {
            _inErrorHandler = false;
        }
    }

    /// <returns>
    /// The innermost mod method on the current stack and the whole stack as "Type.Method" lines, innermost first,
    /// or null if no mod code is on the stack or the exception is coming from the analytics code itself (a failed
    /// network call must not be reported through the network). Only type and method names are ever included:
    /// no arguments, no file paths, no line numbers.
    /// </returns>
    private static (string Location, string Stack)? CaptureModStack()
    {
        string? location = null;
        var lines = new List<string>();

        foreach (var frame in new StackTrace(false).GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType;
            if (method == null || type == null) continue;

            var isMod = type.Assembly == ModAssembly;
            if (isMod && Outermost(type) == typeof(Analytics))
            {
                if (method.Name is nameof(OnFirstChanceException) or nameof(CaptureModStack) or nameof(TrackError)) continue;
                return null;
            }

            // The runtime's own plumbing between the throw and our handler isn't part of the failing call chain.
            if (method.Name.Contains("FirstChanceException")) continue;

            var described = Describe(method);
            if (isMod) location ??= described;
            if (lines.Count < MaxStackFrames) lines.Add(described);
        }

        return location == null ? null : (location, TrimStack(lines));
    }

    /// <summary>
    /// Joins frames into one string no longer than <see cref="MaxStackLength"/>, cutting between frames.
    /// </summary>
    private static string TrimStack(List<string> lines)
    {
        var sb = new StringBuilder();
        foreach (var line in lines)
        {
            if (sb.Length + line.Length + 1 > MaxStackLength) break;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
        }

        return sb.ToString();
    }

    private static Type Outermost(Type type)
    {
        while (type.DeclaringType != null) type = type.DeclaringType;
        return type;
    }

    /// <summary>
    /// "Type.Method" for a frame, reading through compiler-generated lambda, closure and async-state-machine names.
    /// </summary>
    private static string Describe(MethodBase method)
    {
        var name = method.Name;
        if (name == "MoveNext" && method.DeclaringType!.Name.StartsWith('<')) name = method.DeclaringType.Name;
        var close = name.IndexOf('>');
        if (name.StartsWith('<') && close > 1) name = name[1..close];

        var parts = new List<string>();
        for (var t = method.DeclaringType; t != null; t = t.DeclaringType)
        {
            if (t.Name.StartsWith('<')) continue;
            var tick = t.Name.IndexOf('`');
            parts.Insert(0, tick > 0 ? t.Name[..tick] : t.Name);
        }

        parts.Add(name);
        return string.Join('.', parts);
    }

    private static void RecordError(Exception e, string location, string? stack)
    {
        if (SeenExceptions.TryGetValue(e, out _)) return;
        SeenExceptions.AddOrUpdate(e, SeenMarker);

        var type = Clean(e.GetType().Name, "Exception");
        var category = Clean(location, "unknown");
        stack = string.IsNullOrEmpty(stack) ? null : stack;
        lock (Gate)
        {
            // The same failure reached by a different call path is a different report; the same one repeating isn't.
            if (ReportedErrors.Count >= MaxErrorSignatures || !ReportedErrors.Add($"{category}|{type}|{stack}")) return;
        }

        // Flush promptly: the error may be followed by a crash, and this can run on the throwing thread, so the
        // actual sending is moved to the thread pool.
        Enqueue(new PendingEvent { Type = ErrorType, Category = category, Setting = type, Stack = stack }, false);
        _ = Task.Run(FlushAsync);
    }

    /// <summary>
    /// Sends everything queued. Never throws.
    /// </summary>
    public static async Task FlushAsync()
    {
        if (_optedOut || _shuttingDown || Interlocked.Exchange(ref _flushing, 1) == 1) return;

        try
        {
            while (true)
            {
                var batch = TakeBatch();
                if (batch.Count == 0) return;

                if (!await SendAsync(batch)) return;
            }
        }
        catch (Exception e)
        {
            LogFailureOnce(e.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _flushing, 0);
        }
    }

    /// <summary>
    /// Best-effort flush as the process exits. Runs entirely on the calling thread with a hard time limit:
    /// no tasks, no thread pool, no logging. Unity and MelonLoader are tearing down at this point, and starting
    /// asynchronous work or touching the logger then has crashed the game. Safe to call from several places;
    /// only the first call does anything. Registered automatically by <see cref="Initialize"/>.
    /// </summary>
    public static void Shutdown()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) == 1) return;
        _shuttingDown = true;

        try
        {
            AppDomain.CurrentDomain.FirstChanceException -= OnFirstChanceException;
            _timer?.Dispose();
            _timer = null;

            using var cts = new CancellationTokenSource(ShutdownTimeout);
            if (_optedOut) DeliverOptOutBlocking(cts.Token);
            else FlushBlocking(cts.Token);
        }
        catch
        {
            // Nothing sensible to do while exiting.
        }
    }

    /// <summary>
    /// Hooks the ways the process can end. Unity's quit callback only covers quitting from inside the game; closing
    /// the MelonLoader console window or pressing Ctrl+C ends the process without it.
    /// </summary>
    private static void RegisterExitHooks()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();

        if (!OperatingSystem.IsWindows()) return;
        try
        {
            _ctrlHandler = OnConsoleCtrl;
            SetConsoleCtrlHandler(_ctrlHandler, true);
        }
        catch (Exception e)
        {
            ModHelper.Error<EditPlayerData>(e);
        }
    }

    /// <summary>
    /// Runs on a thread Windows creates for the event. Returning false leaves the default handling in place, which
    /// ends the process once this returns (after about five seconds for a console close).
    /// </summary>
    private static bool OnConsoleCtrl(uint ctrlType)
    {
        // 0 Ctrl+C, 1 Ctrl+Break, 2 console window closed, 5 logoff, 6 system shutdown
        if (ctrlType is 0 or 1 or 2 or 5 or 6) Shutdown();
        return false;
    }

    private static void FlushBlocking(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var batch = TakeBatch();
            if (batch.Count == 0) return;

            // No retry: the process is going away, so a failed batch is simply dropped.
            if (PostBlocking(batch, token) is < 200 or >= 300) return;
        }
    }

    /// <summary>
    /// The user opted out but the opt-out event hasn't been confirmed delivered yet; one last attempt.
    /// </summary>
    private static void DeliverOptOutBlocking(CancellationToken token)
    {
        if (!File.Exists(OptOutPath) || File.ReadAllText(OptOutPath).Trim() == OptOutDelivered) return;

        var status = PostBlocking(new List<PendingEvent> { new() { Type = OptOutType } }, token);
        if (!IsTransient(status)) File.WriteAllText(OptOutPath, OptOutDelivered);
    }

    /// <returns>the HTTP status code, or 0 if the request never completed</returns>
    private static int PostBlocking(List<PendingEvent> batch, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
            {
                Content = new StringContent(Serialize(batch), Encoding.UTF8, "application/json")
            };
            using var response = Http.Send(request, token);
            return (int) response.StatusCode;
        }
        catch
        {
            return 0;
        }
    }

    private static void LoadInstallId()
    {
        if (File.Exists(InstallIdPath) && Guid.TryParse(File.ReadAllText(InstallIdPath).Trim(), out var existing))
        {
            _installId = existing.ToString("D");
            _firstRun = false;
            return;
        }

        _installId = Guid.NewGuid().ToString("D");
        _firstRun = true;
        File.WriteAllText(InstallIdPath, _installId);
    }

    /// <summary>
    /// Deletes the stored install ID, leaving the user with no identifier at all.
    /// </summary>
    private static void ForgetInstallId()
    {
        _installId = "";
        _firstRun = false;
        if (File.Exists(InstallIdPath)) File.Delete(InstallIdPath);
    }

    /// <summary>
    /// Removes the next batch from the queue: up to <see cref="MaxBatchSize"/> events, and never more text than
    /// <see cref="MaxBatchChars"/> (stacks make some events much larger than others), but always at least one.
    /// </summary>
    private static List<PendingEvent> TakeBatch()
    {
        lock (Gate)
        {
            var size = 0;
            var count = 0;
            foreach (var e in Queue)
            {
                size += 120 + (e.Category?.Length ?? 0) + (e.Setting?.Length ?? 0) + (e.Stack?.Length ?? 0);
                if (count > 0 && (count >= MaxBatchSize || size > MaxBatchChars)) break;
                count++;
            }

            var batch = Queue.GetRange(0, count);
            Queue.RemoveRange(0, count);
            return batch;
        }
    }

    private static void Enqueue(PendingEvent e, bool allowFlush = true)
    {
        if (_optedOut) return;

        int count;
        lock (Gate)
        {
            if (Queue.Count >= MaxQueued) Queue.RemoveRange(0, Queue.Count - MaxQueued + 1);
            Queue.Add(e);
            count = Queue.Count;
        }

        if (allowFlush && count >= AutoFlushThreshold) _ = FlushAsync();
    }

    /// <returns>the HTTP status code, or 0 if the request never completed</returns>
    private static async Task<(int Status, string? Error)> PostAsync(List<PendingEvent> batch)
    {
        try
        {
            using var content = new StringContent(Serialize(batch), Encoding.UTF8, "application/json");
            using var response = await Http.PostAsync(Endpoint, content);
            return ((int) response.StatusCode, null);
        }
        catch (Exception e)
        {
            return (0, e.Message);
        }
    }

    private static bool IsTransient(int status) => status == 0 || status == 429 || status >= 500;

    /// <returns>false if sending failed and the rest of the queue should wait for the next flush</returns>
    private static async Task<bool> SendAsync(List<PendingEvent> batch)
    {
        var (status, error) = await PostAsync(batch);
        if (status is >= 200 and < 300) return true;

        // A non-transient rejection (bad shape, too large) won't succeed on a retry, so drop the batch.
        if (IsTransient(status)) Requeue(batch);
        LogFailureOnce(error ?? $"HTTP {status}");
        return false;
    }

    /// <summary>
    /// Delivers the lone "opt-out" event, which bypasses the opted-out checks everything else obeys.
    /// Marks it delivered in the opt_out file; a transient failure leaves it pending for the next launch.
    /// </summary>
    private static async Task SendOptOutAsync()
    {
        if (Interlocked.Exchange(ref _optOutSending, 1) == 1) return;

        try
        {
            var (status, error) = await PostAsync(new List<PendingEvent> { new() { Type = OptOutType } });
            if (IsTransient(status))
            {
                LogFailureOnce(error ?? $"HTTP {status}");
                return;
            }

            // Delivered, or permanently rejected; either way there's nothing to retry. Skip the write if the
            // user has opted back in meanwhile, since that deleted the marker.
            if (_optedOut) File.WriteAllText(OptOutPath, OptOutDelivered);
        }
        catch (Exception e)
        {
            LogFailureOnce(e.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _optOutSending, 0);
        }
    }

    private static void Requeue(List<PendingEvent> batch)
    {
        lock (Gate)
        {
            var retry = batch.Where(e => ++e.Attempts < MaxAttempts).ToList();
            Queue.InsertRange(0, retry);
            if (Queue.Count > MaxQueued) Queue.RemoveRange(0, Queue.Count - MaxQueued);
        }
    }

    private static string Serialize(List<PendingEvent> batch)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("modVersion", ModHelperData.Version);
            w.WriteString("gameVersion", _gameVersion);
            w.WriteString("platform", _platform);
            w.WriteStartArray("events");
            foreach (var e in batch)
            {
                w.WriteStartObject();
                w.WriteString("type", e.Type);
                if (e.Type == LaunchType)
                {
                    w.WriteString("installId", e.InstallId);
                    w.WriteBoolean("firstRun", e.FirstRun);
                }
                else
                {
                    if (e.Category != null) w.WriteString("category", e.Category);
                    if (e.Setting != null) w.WriteString("setting", e.Setting);
                    if (e.Stack != null) w.WriteString("stack", e.Stack);
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Clean(string? value, string fallback = "")
    {
        var s = value?.Trim() ?? "";
        if (s.Length == 0) return fallback;
        return s.Length > MaxFieldLength ? s[..MaxFieldLength] : s;
    }

    private static void LogFailureOnce(string reason)
    {
        if (_loggedFailure || _shuttingDown) return;
        _loggedFailure = true;
        ModHelper.Log<EditPlayerData>($"Analytics unavailable ({reason}); continuing without it.");
    }
}
