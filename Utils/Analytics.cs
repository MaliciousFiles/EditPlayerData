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
    // TODO: set to the deployed Worker's URL. While this contains "<", nothing is ever sent.
    private const string Endpoint = "https://epd.malcolmroalson.com/v1/events";

    private const string LaunchType = "launch";
    private const string FeatureType = "feature";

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

    private static Timer? timer;
    private static bool initialized;
    private static bool launchSent;
    private static bool optedOut;
    private static bool loggedFailure;
    private static int flushing;

    private static string installId = "";
    private static bool firstRun;

    // Captured on the main thread in Initialize(); Unity's Application API isn't safe from the thread pool.
    private static string gameVersion = "unknown";
    private static string platform = "unknown";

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
    /// </summary>
    public static bool Enabled
    {
        get => !optedOut;
        set
        {
            optedOut = !value;
            try
            {
                Directory.CreateDirectory(AnalyticsDir);
                if (optedOut)
                {
                    File.WriteAllText(OptOutPath, "");
                    lock (Gate) Queue.Clear();
                }
                else File.Delete(OptOutPath);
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
        if (initialized) return;
        initialized = true;

        try
        {
            Directory.CreateDirectory(AnalyticsDir);
            optedOut = File.Exists(OptOutPath);
            LoadInstallId();

            gameVersion = Clean(Application.version, "unknown");
            platform = Application.productName.Contains("Epic", StringComparison.OrdinalIgnoreCase) ? "epic" : "steam";

            timer = new Timer(_ => FlushAsync(), null, FlushInterval, FlushInterval);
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
        try
        {
            if (File.Exists(InstallIdPath)) File.Delete(InstallIdPath);
            LoadInstallId();
            launchSent = false;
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
        if (launchSent || string.IsNullOrEmpty(installId)) return;
        launchSent = true;
        Enqueue(new PendingEvent { Type = LaunchType, InstallId = installId, FirstRun = firstRun });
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
        if (optedOut || !IsConfigured || Interlocked.Exchange(ref flushing, 1) == 1) return;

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

                if (!await SendAsync(batch)) return;
            }
        }
        catch (Exception e)
        {
            LogFailureOnce(e.Message);
        }
        finally
        {
            Interlocked.Exchange(ref flushing, 0);
        }
    }

    /// <summary>
    /// Best-effort blocking flush for application quit, capped at a few seconds.
    /// </summary>
    public static void Shutdown()
    {
        try
        {
            timer?.Dispose();
            timer = null;
            Task.Run(FlushAsync).Wait(ShutdownTimeout);
        }
        catch (Exception e)
        {
            LogFailureOnce(e.Message);
        }
    }

    private static bool IsConfigured => !Endpoint.Contains('<');

    private static void LoadInstallId()
    {
        if (File.Exists(InstallIdPath) && Guid.TryParse(File.ReadAllText(InstallIdPath).Trim(), out var existing))
        {
            installId = existing.ToString("D");
            firstRun = false;
            return;
        }

        installId = Guid.NewGuid().ToString("D");
        firstRun = true;
        File.WriteAllText(InstallIdPath, installId);
    }

    private static void Enqueue(PendingEvent e)
    {
        if (optedOut) return;

        int count;
        lock (Gate)
        {
            if (Queue.Count >= MaxQueued) Queue.RemoveRange(0, Queue.Count - MaxQueued + 1);
            Queue.Add(e);
            count = Queue.Count;
        }

        if (count >= AutoFlushThreshold) _ = FlushAsync();
    }

    /// <returns>false if sending failed and the rest of the queue should wait for the next flush</returns>
    private static async Task<bool> SendAsync(List<PendingEvent> batch)
    {
        try
        {
            using var content = new StringContent(Serialize(batch), Encoding.UTF8, "application/json");
            using var response = await Http.PostAsync(Endpoint, content);

            if (response.IsSuccessStatusCode) return true;

            // The Worker rejected the request itself (bad shape, too large, rate limited); retrying the
            // same payload won't help, so drop it. Only server errors and rate limiting are worth another try.
            if ((int) response.StatusCode >= 500 || (int) response.StatusCode == 429) Requeue(batch);
            LogFailureOnce($"HTTP {(int) response.StatusCode}");
            return false;
        }
        catch (Exception e)
        {
            Requeue(batch);
            LogFailureOnce(e.Message);
            return false;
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
            w.WriteString("gameVersion", gameVersion);
            w.WriteString("platform", platform);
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
        if (loggedFailure) return;
        loggedFailure = true;
        ModHelper.Log<EditPlayerData>($"Analytics unavailable ({reason}); continuing without it.");
    }
}
