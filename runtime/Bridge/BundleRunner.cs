using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace Bridge;

/// <summary>
/// 在 Mod 初始化前把带 .ab 的激活 Mod 准备到 prepared-bundles。
/// 原版放在管理器导入期执行；这里先做同语义的启动期准备，便于真机验证，
/// 后续可平移到 :modmanager 的 hostfxr 宿主。
/// </summary>
internal static class BundleRunner
{
    internal static void Prepare()
    {
        if (Environment.GetEnvironmentVariable("GGBH_BUNDLE_FALLBACK") != "1")
        {
            Status.Log("bundle preparation is manager-side; in-game fallback disabled");
            return;
        }
        try
        {
            var modRoot = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
            var runtimeRoot = Environment.GetEnvironmentVariable("GGBH_RUNTIME_ROOT") ?? AppContext.BaseDirectory;
            if (string.IsNullOrEmpty(modRoot) || !Directory.Exists(modRoot)) return;
            var dll = Path.Combine(runtimeRoot, "BundlePrep.dll");
            if (!File.Exists(dll)) { Status.Log("bundle preparation skipped: BundlePrep.dll missing"); return; }

            var context = AssemblyLoadContext.GetLoadContext(typeof(BundleRunner).Assembly)
                          ?? AssemblyLoadContext.Default;
            context.Resolving += (_, name) =>
            {
                var candidate = Path.Combine(runtimeRoot, name.Name + ".dll");
                return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
            };
            var assembly = context.Assemblies.FirstOrDefault(a => a.GetName().Name == "BundlePrep")
                           ?? context.LoadFromAssemblyPath(dll);
            var preparer = assembly.GetType("GGBH.BundlePrep.BundlePreparer", throwOnError: true)!;
            var prepare = preparer.GetMethod("Prepare", BindingFlags.Public | BindingFlags.Static)
                          ?? throw new MissingMethodException("BundlePreparer.Prepare");
            var cacheRoot = Path.GetFullPath(Path.Combine(runtimeRoot, "..", "prepared-bundles"));
            Directory.CreateDirectory(cacheRoot);

            foreach (var dir in Directory.GetDirectories(modRoot, "MB_*").OrderBy(p => p, StringComparer.Ordinal))
            {
                var bundles = Directory.GetFiles(dir, "*.ab", SearchOption.AllDirectories).Length
                              + Directory.GetFiles(dir, "*.bundle", SearchOption.AllDirectories).Length
                              + Directory.GetFiles(dir, "*.unity3d", SearchOption.AllDirectories).Length;
                if (bundles == 0) continue;
                var id = Path.GetFileName(dir)[3..];
                var ready = Path.Combine(cacheRoot, "v1", id, "ready.json");
                if (File.Exists(ready)) { Status.Log($"bundle cache present: {id}"); SmokeTest(dir); continue; }
                try
                {
                    var index = prepare.Invoke(null, new object?[] { dir, cacheRoot, null });
                    Status.Log($"bundle prepared: {id}; files={bundles}; index={index?.GetType().Name}");
                    SmokeTest(dir);
                }
                catch (Exception e)
                {
                    var inner = e is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : e;
                    Status.Log($"bundle preparation failed for {id}: {inner.GetType().Name}: {inner.Message}");
                }
            }
        }
        catch (Exception e)
        {
            Status.Log("bundle preparation failed: " + e);
        }
    }

    /// <summary>用原始路径触发 BundleRoute，确认转换后的包能被 Unity 打开。</summary>
    private static void SmokeTest(string modRoot)
    {
        if (Environment.GetEnvironmentVariable("GGBH_BUNDLE_SMOKE") == "0") return;
        try
        {
            var sample = Directory.GetFiles(modRoot, "*.ab", SearchOption.AllDirectories).FirstOrDefault();
            if (sample == null) return;
            var type = Type.GetType("UnityEngine.AssetBundle, UnityEngine.AssetBundleModule", throwOnError: true)!;
            var load = type.GetMethod("LoadFromFile", new[] { typeof(string) })
                       ?? throw new MissingMethodException("AssetBundle.LoadFromFile");
            var bundle = load.Invoke(null, new object[] { sample });
            Status.Log($"bundle smoke: {Path.GetFileName(sample)} loaded={bundle != null}");
            if (bundle != null)
                type.GetMethod("Unload", new[] { typeof(bool) })?.Invoke(bundle, new object[] { true });
        }
        catch (Exception e)
        {
            var inner = e is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : e;
            Status.Log("bundle smoke failed: " + inner.GetType().Name + ": " + inner.Message);
        }
    }
}
