using System;
using System.Runtime.InteropServices;
using System.IO;
using System.Threading;
using System.Reflection;

namespace Bridge;

/// <summary>
/// 托管入口。native 侧（cpp/clr_host.cpp）通过 Mono embedding 调用：
///   mono_domain_assembly_open(BridgeRuntime.dll) -> Bridge.Entry.Boot()
/// 必须是 public static、无参、返回 int。
/// </summary>
public static class Entry
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EngineCallback();
    private static readonly EngineCallback EngineCallbackRoot = InitializeOnEngineThread;

    private static int InitializeOnEngineThread()
    {
        try
        {
            Status.Log("engine-thread managed callback entered");
            try
            {
                var globals = Type.GetType("g, Assembly-CSharp", throwOnError: true);
                var manager = globals.GetProperty("mod", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                var count = manager?.GetType().GetProperty("loadedModCount")?.GetValue(manager);
                Status.Log($"interop engine-thread probe: g.mod={manager?.GetType().FullName}, loadedModCount={count}");
            }
            catch (Exception probeError) { Status.Log("interop probe failed: " + probeError); }

            // Mod 自己的日志（MelonLogger）在本机走 DllImport 时是静默丢失的，
            // 路径解析也必须实测。两者都在加载 Mod 之前装好。
            ModDiagnostics.Install();

            var probeModeFile = Path.Combine(Environment.GetEnvironmentVariable("GGBH_MOD_ROOT") ?? ".", "compat-probe-mode.txt");
            if (File.Exists(probeModeFile))
            {
                var mode = File.ReadAllText(probeModeFile).Trim();
                if (!string.IsNullOrEmpty(mode))
                {
                    var probe = Type.GetType("BridgeCompatProbes.ProbeEntry, BridgeCompatProbes", throwOnError: true);
                    probe.GetMethod("Run", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { mode });
                    Status.Log("compatibility probe completed: " + mode);
                    Status.Write("probe_passed_" + mode, Native.LoadedModCount());
                    return 0;
                }
            }
            var codeCount = ModLoader.LoadAll();
            Status.Write(ModLoader.FailureCount == 0 ? "initialized" : "initialized_with_code_errors", Native.LoadedModCount());
            Status.Log($"code mod entrypoints initialized={codeCount}");
            return 0;
        }
        catch (Exception e)
        {
            Status.Fail("engine-thread", e);
            return -1;
        }
    }

    /// <summary>
    /// 原版 GGBH.ModBridge.Entry.Bootstrap —— hostfxr 以
    /// UNMANAGEDCALLERSONLY 方式拿到的入口，签名 (IntPtr, int)。
    /// 原版日志：Starting private development managed runtime -> Managed runtime startup returned 0
    ///           -> ConfMgr.Init entered -> Original ModMgr.LoadAllMod entered
    /// 所以这里要做的就是调 ConfMgr.Init。
    /// </summary>
    [UnmanagedCallersOnly]
    public static int Bootstrap(IntPtr arg, int size)
    {
        try
        {
            Status.Initialize();
            Status.Write("bootstrap-entered");
            // Runtime preparation runs on the host worker. Unity APIs run only
            // through the native engine-thread pump registered below.
            var probe = Path.Combine(Environment.GetEnvironmentVariable("GGBH_MOD_ROOT") ?? ".", "boot-probe.txt");
            File.WriteAllText(probe, $"managed runtime up at {DateTime.Now:HH:mm:ss.fff}");
            Il2CppBoot.Start();
            Native.RegisterEngineCallback(Marshal.GetFunctionPointerForDelegate(EngineCallbackRoot));
            Status.Write("waiting_for_engine_thread", Native.LoadedModCount());
            return 0;
        }
        catch (Exception e)
        {
            Status.Fail("bootstrap", e);
            return -1;
        }
    }

    /// <summary>
    /// 由 native 侧 mono_runtime_invoke 调用（无参）。
    /// 返回 0 表示已接管；异常一律在这里兜住，别让它穿到 native。
    /// </summary>
    public static int Boot()
    {
        try
        {
            Status.Initialize();
            Status.Write("boot-entered");

            // 诊断阶段：先不起托管线程，纯粹验证"能进入托管代码"
            var probe = Path.Combine(Environment.GetEnvironmentVariable("GGBH_MOD_ROOT") ?? ".", "boot-probe.txt");
            File.WriteAllText(probe, $"entered managed at {DateTime.Now:HH:mm:ss.fff}");

            if (Environment.GetEnvironmentVariable("GGBH_SKIP_THREAD") == "1") return 0;

            var worker = new Thread(Worker) { IsBackground = true, Name = "ggbh-boot" };
            worker.Start();
            return 0;
        }
        catch (Exception e)
        {
            Status.Fail("boot", e);
            return -1;
        }
    }

    /// <summary>
    /// 不能在这里同步等 domain：Unity 还没初始化完，il2cpp_domain_get() 会是 null。
    /// 所以托管侧靠轮询，等引擎自己把 domain 建起来。
    /// </summary>
    private static void Worker()
    {
        try
        {
            Status.Log("waiting for il2cpp domain");
            var deadline = DateTime.UtcNow.AddSeconds(150);
            while (DateTime.UtcNow < deadline && !Native.EngineReady())
                Thread.Sleep(50);

            if (!Native.EngineReady())
            {
                Status.Fail("engine", new TimeoutException("il2cpp domain never became ready"));
                return;
            }
            Status.Log($"domain ready, mod path = {Native.ReadGameModPath() ?? "(unknown)"}");
            Native.Attach();

            Il2CppBoot.Start();

            var loaded = ModLoader.LoadAll();
            Status.Write(loaded > 0 ? "initialized" : "initialized_with_platform_skips", loaded);
        }
        catch (Exception e)
        {
            Status.Fail("worker", e);
        }
    }
}
