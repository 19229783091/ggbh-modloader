using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Bridge;

/// <summary>libggbhbridge.so 的托管侧入口（导出见 cpp/exports.map）。</summary>
internal static class Native
{
    private const string Lib = "ggbhbridge";

    [DllImport(Lib, EntryPoint = "ggbh_engine_ready")]
    private static extern byte EngineReadyJni();

    [DllImport(Lib, EntryPoint = "ggbh_register_engine_callback")]
    internal static extern void RegisterEngineCallback(IntPtr callback);

    [DllImport(Lib, EntryPoint = "ggbh_loaded_mod_count_cached")]
    internal static extern int LoadedModCount();

    [DllImport(Lib, EntryPoint = "ggbh_il2cpp_attach")]
    private static extern IntPtr AttachRaw();

    [DllImport(Lib, EntryPoint = "ggbh_read_mod_path")]
    private static extern int ReadModPathRaw(byte[] buffer, int capacity);

    [DllImport(Lib, EntryPoint = "ggbh_mod_hook")]
    internal static extern IntPtr Hook(IntPtr target, IntPtr replace, out IntPtr origin);

    [DllImport(Lib, EntryPoint = "ggbh_mod_unhook")]
    internal static extern int Unhook(IntPtr target);

    [DllImport(Lib, EntryPoint = "ggbh_conf_init")]
    private static extern int ConfInitRaw();

    /// <summary>调游戏的 ConfMgr.Init（原版托管层做的事）。</summary>
    internal static int ConfInit() => ConfInitRaw();

    /// <summary>il2cpp domain 是否已就绪（Unity 初始化之后才为 true）。</summary>
    internal static bool EngineReady() => EngineReadyJni() != 0;

    /// <summary>把当前线程挂到 il2cpp domain；跨边界调用前必须做。</summary>
    internal static bool Attach() => AttachRaw() != IntPtr.Zero;

    /// <summary>
    /// 反射读游戏的 ModMgr.pathModExportData（本地缓存目录）。
    /// 游戏自己知道 mod 放哪，比自己猜路径靠谱。
    /// </summary>
    internal static string ReadGameModPath()
    {
        var buf = new byte[512];
        int n = ReadModPathRaw(buf, buf.Length);
        return n <= 0 ? null : Encoding.UTF8.GetString(buf, 0, n);
    }
}
