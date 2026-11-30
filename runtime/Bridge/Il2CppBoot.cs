using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.InteropServices;

using Il2CppInterop.Runtime.Startup;

namespace Bridge;

/// <summary>
/// il2cpp 互操作层启动。interop/*.dll 是针对这一版 libil2cpp 离线生成的代理程序集
/// （Il2CppDumper + Il2CppInterop.Generator），必须与游戏版本严格对应。
/// </summary>
internal static class Il2CppBoot
{
    private static bool _started;

    internal static void Start()
    {
        if (_started) return;

        var baseDir = Environment.GetEnvironmentVariable("GGBH_RUNTIME_ROOT") ?? AppContext.BaseDirectory;
        var interopDir = Path.Combine(baseDir, "interop");
        if (!Directory.Exists(interopDir)) interopDir = baseDir;

        // hostfxr loads BridgeRuntime in a component context. Proxies and Runtime
        // must share that context or each gets its own BaseHost singleton.
        var context = AssemblyLoadContext.GetLoadContext(typeof(Il2CppBoot).Assembly)
            ?? AssemblyLoadContext.Default;
        Assembly Resolve(AssemblyLoadContext ctx, AssemblyName name)
        {
            foreach (var existing in context.Assemblies)
                if (existing.GetName().Name == name.Name) return existing;
            foreach (var dir in new[] { interopDir, baseDir })
            {
                var candidate = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(candidate)) {
                    var loaded = context.LoadFromAssemblyPath(candidate);
                    Status.Log($"resolved {name.Name} in {context.Name ?? "unnamed"}");
                    return loaded;
                }
            }
            return null;
        }
        context.Resolving += Resolve;
        if (context != AssemblyLoadContext.Default) AssemblyLoadContext.Default.Resolving += Resolve;

        // Upstream targets GameAssembly; Android's equivalent is libil2cpp.so.
        NativeLibrary.SetDllImportResolver(typeof(Il2CppInterop.Runtime.IL2CPP).Assembly,
            (name, assembly, paths) => name.Contains("GameAssembly", StringComparison.OrdinalIgnoreCase)
                || name.Contains("il2cpp", StringComparison.OrdinalIgnoreCase)
                ? NativeLibrary.Load(Environment.GetEnvironmentVariable("GGBH_IL2CPP_PATH") ?? "libil2cpp.so")
                : IntPtr.Zero);

        // Il2CppInterop 用 System.Version 表示 Unity 版本；f1c1 这类后缀不会进来
        // This game advertises a channel-specific Unity version, while its
        // IL2CPP native layouts match the 2020.3.49 profile used by the original
        // Android bridge (class bits 27.1 and the GenericMethod bool shim).
        var unity = Environment.GetEnvironmentVariable("GGBH_UNITY_VERSION") ?? "2020.3.49";
        if (!Version.TryParse(unity, out var unityVersion)) unityVersion = new Version(2020, 3, 49);
        Status.Log($"IL2CPP native layout profile={unityVersion}; override=GGBH_UNITY_VERSION");

        // Match the original Android bridge's conservative GC policy: the
        // managed wrapper cache is disabled before any generated wrapper is used.
        DisableWrapperCache();
        CompatibilityStatus.DisabledFeature("RunFinalizerHook", "ARM64 finalizer target is intentionally not installed");
        CompatibilityStatus.DisabledFeature("MetadataIndexHook", "deferred until ARM64 layout is verified");

        var runtime = Il2CppInteropRuntime.Create(new RuntimeConfiguration
        {
            UnityVersion = unityVersion,
            DetourProvider = new DobbyDetourProvider(),
        });
        EnableHarmonySupport(runtime, context, baseDir);
        runtime.Start();
        _started = true;

        Status.Log($"il2cpp interop started (unity {unityVersion})");
        Diagnostics();
    }

    private static void EnableHarmonySupport(Il2CppInteropRuntime runtime, AssemblyLoadContext context, string baseDir)
    {
        var file = Path.Combine(baseDir, "Il2CppInterop.HarmonySupport.dll");
        if (!File.Exists(file))
        {
            CompatibilityStatus.DisabledFeature("HarmonySupport", "adapter assembly missing");
            return;
        }
        var assembly = context.LoadFromAssemblyPath(file);
        var support = assembly.GetType("Il2CppInterop.HarmonySupport.HarmonySupport", throwOnError: true);
        var method = support.GetMethod("AddHarmonySupport", BindingFlags.Public | BindingFlags.Static);
        method.MakeGenericMethod(typeof(Il2CppInteropRuntime)).Invoke(null, new object[] { runtime });
        Status.Log("IL2CPP Harmony support registered");
    }

    private static void DisableWrapperCache()
    {
        try
        {
            var pool = Type.GetType("Il2CppInterop.Runtime.Runtime.Il2CppObjectPool, Il2CppInterop.Runtime", throwOnError: false);
            var property = pool?.GetProperty("DisableCaching", BindingFlags.Public | BindingFlags.Static);
            if (property?.CanWrite == true)
            {
                property.SetValue(null, true);
                Status.Log("interop wrapper cache disabled");
            }
            else Status.Log("interop wrapper cache switch unavailable");
        }
        catch (Exception e) { Status.Log("interop wrapper cache disable failed: " + e.Message); }
    }

    private static void Diagnostics()
    {
        try
        {
            var t = Type.GetType("Il2CppModMgr, Assembly-CSharp") ?? Type.GetType("ModMgr, Assembly-CSharp");
            Status.Log(t == null
                ? "ModMgr not resolved — interop 目录或版本不匹配"
                : $"ModMgr resolved: {t.FullName}");
        }
        catch (Exception e)
        {
            Status.Log("diagnostics failed: " + e.Message);
        }
    }
}
