using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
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
/// </summary>
public static class Analytics
{
    private const string Endpoint = "https://epd.malcolmroalson.com/v1/events";

    private const string LaunchType = "launch";
    private const string FeatureType = "feature";
    private const string OptOutType = "opt_out";

    // Contents of the opt_out marker file: "pending" until the opt-out event has been delivered.
    private const string OptOutPending = "pending";
    private const string OptOutDelivered = "sent";

    // Mirrors the Worker's limits (50 events and 16 KB per request, 64 chars per field).
    private const int MaxBatchSize = 50;
    private const int MaxFieldLength = 64;
    private const int MaxQueued = 500;
    private const int MaxAttempts = 3;
    private const int AutoFlushThreshold = 20;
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
    private static Task? _optOutTask;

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
                    _optOutTask = SendOptOutAsync();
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
            if (_optedOut && File.ReadAllText(OptOutPath).Trim() != OptOutDelivered) _optOutTask = SendOptOutAsync();

            _timer = new Timer(o => _ = FlushAsync(), null, FlushInterval, FlushInterval);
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
    /// Sends everything queued. Never throws.
    /// </summary>
    public static async Task FlushAsync()
    {
        if (_optedOut || Interlocked.Exchange(ref _flushing, 1) == 1) return;

        try
        {
            while (true)
            {
                List<PendingEvent> batch;
                lock (Gate)
                {
                    batch = Queue.Take(MaxBatchSize).ToList();
                    Queue.RemoveRange(0, batch.Count);
                }
                if (batch.Count == 0) return;

                Debug.Log($"FLUSHED {batch.Count}");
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
    /// Best-effort blocking flush for application quit, capped at a few seconds.
    /// </summary>
    public static void Shutdown()
    {
        Debug.Log("HIT SHUTDOWN");
        try
        {
            _timer?.Dispose();
            _timer = null;
            Task.WhenAll(Task.Run(FlushAsync), _optOutTask ?? Task.CompletedTask).Wait(ShutdownTimeout);
            Debug.Log("SHUTDOWN DONE");
        }
        catch (Exception e)
        {
            LogFailureOnce(e.Message);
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

    private static void Enqueue(PendingEvent e)
    {
        if (_optedOut) return;

        int count;
        lock (Gate)
        {
            if (Queue.Count >= MaxQueued) Queue.RemoveRange(0, Queue.Count - MaxQueued + 1);
            Queue.Add(e);
            count = Queue.Count;
        }

        if (count >= AutoFlushThreshold) _ = FlushAsync();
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
        if (_loggedFailure) return;
        _loggedFailure = true;
        ModHelper.Log<EditPlayerData>($"Analytics unavailable ({reason}); continuing without it.");
    }
}
