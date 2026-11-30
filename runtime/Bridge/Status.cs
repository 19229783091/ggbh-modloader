using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Bridge;

/// <summary>
/// 状态回写：&lt;modRoot&gt;/ModBridge/{runtime.json, runtime.log}
/// 管理器进程读这两个文件显示"上次是否加载成功"。
/// </summary>
internal static class Status
{
    private static string _dir;
    private static string _json;
    private static string _log;
    private static readonly object Gate = new();

    internal static void Initialize()
    {
        var root = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
        if (string.IsNullOrEmpty(root)) root = AppContext.BaseDirectory;
        _dir = Path.Combine(root, "ModBridge");
        Directory.CreateDirectory(_dir);
        _json = Path.Combine(_dir, "runtime.json");
        _log = Path.Combine(_dir, "runtime.log");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Fail("unhandled", e.ExceptionObject as Exception);
    }

    internal static void Log(string line)
    {
        try
        {
            lock (Gate)
                File.AppendAllText(_log, $"[{DateTime.Now:HH:mm:ss.fff}] {line}{Environment.NewLine}", Encoding.UTF8);
        }
        catch { /* 日志失败不能影响游戏 */ }
    }

    internal static void Write(string phase, int loadedCount = 0, string error = null)
    {
        try
        {
            var payload = new
            {
                schema = 1,
                phase,
                status = error == null ? phase : "failed",
                version = "0.1.0",
                runtime = Environment.Version.ToString(),
                loadedCount,
                error,
                il2cppAttached = Native.EngineReady(),
                gameModPath = SafeModPath(),
                compatibilityDisabled = CompatibilityStatus.Snapshot(),
                timestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            var text = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            var tmp = _json + ".tmp";
            lock (Gate)
            {
                File.WriteAllText(tmp, text, Encoding.UTF8);
                File.Move(tmp, _json, overwrite: true);
            }
            Log($"{phase} loaded={loadedCount} err={error ?? "-"}");
        }
        catch { }
    }

    internal static void Fail(string where, Exception e)
    {
        Write("failed", error: $"{where}: {e?.GetType().Name}: {e?.Message}");
        Log(e?.ToString() ?? where);
    }

    private static string SafeModPath()
    {
        try { return Native.EngineReady() ? Native.ReadGameModPath() : null; }
        catch { return null; }
    }
}
