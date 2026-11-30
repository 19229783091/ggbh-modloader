using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

using HarmonyLib;

namespace Bridge;

/// <summary>
/// 从 &lt;modRoot&gt;/ModExportData/MB_&lt;id&gt;/payload 里加载代码 Mod。
/// 管理器激活时已经做过"只搬自己的东西"+ 兼容黑名单过滤，这里只负责加载与打补丁。
/// </summary>
internal static class ModLoader
{
    private static readonly List<Assembly> Loaded = new();
    private static readonly List<object> Instances = new();
    private static readonly Dictionary<string, string> LoadedSources = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<Assembly, string> SourcePaths = new();
    internal static int FailureCount { get; private set; }

    internal static int LoadAll()
    {
        var root = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
        if (string.IsNullOrEmpty(root)) { Status.Log("GGBH_MOD_ROOT unset"); return 0; }

        var dir = root; // native passes the already-activated ModExportData root
        if (!Directory.Exists(dir)) { Status.Log("no ModExportData dir"); return 0; }

        BundleRunner.Prepare();
        InstallRuntimeHooks();
        var patched = 0;
        foreach (var mb in Directory.GetDirectories(dir, "MB_*").OrderBy(p => p))
        {
            var payload = Path.Combine(mb, "payload");
            if (!Directory.Exists(payload)) payload = mb; // activated layout is flat
            try { patched += LoadOne(payload); }
            catch (Exception e) { Status.Log($"mod {Path.GetFileName(mb)} failed: {e.Message}"); }
        }
        try
        {
            LoadHelper().GetType("GGBH.Compat.GameApi", throwOnError: true)
                .GetMethod("AfterModsLoaded", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
        }
        catch (Exception e) { Status.Log("after-mods hook failed: " + (e.InnerException ?? e)); }
        return patched;
    }

    private static int LoadOne(string payload)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (_, args) => ResolveFrom(payload, args.Name);

        var all = Directory.GetFiles(payload, "*.dll", SearchOption.AllDirectories);
        bool IsCode(string p) => p.Replace('\\', '/').Contains("/ModCode/", StringComparison.OrdinalIgnoreCase);

        // 依赖先加载：ModCode 之外的 dll 通常是该 Mod 自带的第三方库
        foreach (var dep in all.Where(p => !IsCode(p))) TryLoad(dep);

        var patched = 0;
        var seenCodeIdentities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var code in all.Where(IsCode).Where(p =>
            !Path.GetFileName(p).StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase)
            && !Path.GetFileName(p).StartsWith("Il2Cpp", StringComparison.OrdinalIgnoreCase)))
        {
            string identity;
            try { identity = AssemblyName.GetAssemblyName(code).Name ?? Path.GetFileNameWithoutExtension(code); }
            catch (Exception e) { Status.Log($"code identity read failed {Path.GetFileName(code)}: {e.Message}"); FailureCount++; continue; }
            if (seenCodeIdentities.TryGetValue(identity, out var first))
            {
                Status.Log($"skipping duplicate code assembly identity {identity}: {Path.GetFileName(code)}; selected {Path.GetFileName(first)}");
                continue;
            }
            seenCodeIdentities[identity] = code;
            var asm = TryLoad(code);
            if (asm == null) { FailureCount++; continue; }
            try
            {
                var types = GetLoadableTypes(asm);
                var entry = types.FirstOrDefault(t => t.Name == "ModMain");
                var init = entry?.GetMethod("Init", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static,
                    null, Type.EmptyTypes, null);
                if (init != null)
                {
                    var instance = init.IsStatic ? null : Activator.CreateInstance(entry);
                    PrepareModContract(entry, code);
                    // Mod 的 Init 里通常最后才 PatchAll。这里前后各取一次全局 patch 数，
                    // 才能区分「Init 跑完了」和「patch 真的装上了」——原版也是这么记的
                    // （Harmony.GetAllPatchedMethods().Count() 写进 code-runtime.json）。
                    var before = Harmony.GetAllPatchedMethods().Count();
                    try { init.Invoke(instance, null); }
                    catch (Exception initError)
                    {
                        var inner = initError is System.Reflection.TargetInvocationException tie ? tie.InnerException ?? initError : initError;
                        Status.Log($"mod entry init threw {entry.FullName}: {inner.GetType().FullName}: {inner.Message}");
                        Status.Log(inner.ToString());
                        if (inner.StackTrace != null) Status.Log("stack: " + inner.StackTrace);
                        throw;
                    }
                    InstallResourceCompatibility(asm);
                    var after = Harmony.GetAllPatchedMethods().Count();
                    if (instance != null) Instances.Add(instance);
                    Status.Log($"initialized {entry.FullName} ({Path.GetFileName(code)}); patched methods {before} -> {after}");
                    patched++;
                }
                else if (types.Any(t => t.GetCustomAttributesData().Any(a => a.AttributeType.Namespace == "HarmonyLib")))
                {
                    new Harmony(asm.GetName().Name).PatchAll(asm);
                    patched++;
                    Status.Log($"patched {asm.GetName().Name} ({Path.GetFileName(code)})");
                }
                else Status.Log($"dependency only: {asm.GetName().Name}");
            }
            catch (Exception e)
            {
                FailureCount++;
                Status.Log($"code initialization failed {Path.GetFileName(code)}: {e}");
                if (e is ReflectionTypeLoadException typeErrors)
                    foreach (var error in typeErrors.LoaderExceptions) Status.Log("dependency: " + error?.Message);
            }
        }
        return patched;
    }

    // Some Mods expect the host to publish their module location before Init() runs.
    // MOD_Tc85Yz.ModMain reads a static DllPath and immediately builds a FileSystemWatcher
    // on its directory; the field is never assigned inside the assembly (no stsfld anywhere,
    // empty .cctor), so the original launcher must inject it. Without that the very first
    // statement of Init throws and the Mod never patches anything.
    private static void PrepareModContract(Type entry, string code)
    {
        try
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            string Read(string name)
            {
                var field = entry.GetField(name, flags);
                return field != null && field.FieldType == typeof(string) ? (string)field.GetValue(null) : null;
            }
            void Write(string name, string value)
            {
                var field = entry.GetField(name, flags);
                if (field == null || field.FieldType != typeof(string) || field.IsInitOnly || field.IsLiteral) return;
                field.SetValue(null, value);
            }
            var home = Read("HomePath");
            var dll = Read("DllPath");
            if (home == null && dll == null) return;
            Status.Log($"mod contract {entry.Name}: HomePath={home ?? "<null>"} DllPath={dll ?? "<null>"}");
            if (string.IsNullOrEmpty(dll))
            {
                Write("DllPath", code);
                dll = code;
                Status.Log("mod contract: DllPath seeded = " + code);
            }
            var watch = Path.GetDirectoryName(dll);
            if (!string.IsNullOrEmpty(watch) && !Directory.Exists(watch))
            {
                Directory.CreateDirectory(watch);
                Status.Log("mod contract: created watch directory " + watch);
            }
        }
        catch (Exception e) { Status.Log("mod contract prepare failed: " + e.Message); }
    }

    private static Type[] GetLoadableTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e)
        {
            foreach (var error in e.LoaderExceptions) Status.Log("type dependency: " + error);
            return e.Types.Where(t => t != null).ToArray();
        }
    }

    private static Assembly LoadHelper()
    {
        var runtimeRoot = Environment.GetEnvironmentVariable("GGBH_RUNTIME_ROOT") ?? AppContext.BaseDirectory;
        var file = Path.Combine(runtimeRoot, "BridgeCompat.dll");
        if (!File.Exists(file)) throw new FileNotFoundException("BridgeCompat.dll missing", file);
        var context = AssemblyLoadContext.GetLoadContext(typeof(ModLoader).Assembly);
        return context.Assemblies.FirstOrDefault(a => a.GetName().Name == "BridgeCompat")
            ?? context.LoadFromAssemblyPath(file);
    }

    private static void InstallRuntimeHooks()
    {
        try
        {
            var api = LoadHelper().GetType("GGBH.Compat.GameApi", throwOnError: true);
            foreach (var method in new[] { "InstallBundleRoute", "InstallModTableHooks", "InstallHarmonyTolerance", "InstallNpcInfoProbe", "InstallWorldStageProbe", "InstallNpcCreation", "InstallEvilLuckFix", "RunModConfigImport", "InstallWorldDiagnostics" })
            {
                try { api.GetMethod(method, BindingFlags.Public | BindingFlags.Static).Invoke(null, null); }
                catch (Exception e) { Status.Log(method + " failed: " + (e.InnerException ?? e)); }
            }
        }
        catch (Exception e) { Status.Log("bundle route install failed: " + e.Message); }
    }

    private static void InstallResourceCompatibility(Assembly assembly)
    {
        if (assembly.GetName().Name != "Fatury") return;
        LoadHelper().GetType("GGBH.Compat.GameApi", throwOnError: true)
            .GetMethod("InstallFatury", BindingFlags.Public | BindingFlags.Static)
            .Invoke(null, new object[] { assembly });
        Status.Log("Fatury Android resource compatibility installed");
    }

    private static Assembly TryLoad(string path)
    {
        try
        {
            return LoadAdapted(path);
        }
        catch (Exception e)
        {
            var inner = e is System.Reflection.TargetInvocationException tie ? tie.InnerException ?? e : e;
            Status.Log($"load {Path.GetFileName(path)} failed: {inner.GetType().FullName}: {inner.Message}");
            Status.Log(inner.ToString());
            if (inner.StackTrace != null) Status.Log("stack: " + inner.StackTrace);
            return null;
        }
    }

    private static Assembly LoadAdapted(string path)
    {
        path = Path.GetFullPath(path);
        var name = AssemblyName.GetAssemblyName(path);
        var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(ModLoader).Assembly);
        var existing = context.Assemblies.FirstOrDefault(a => a.GetName().Name == name.Name);
        if (existing != null)
        {
            if (LoadedSources.TryGetValue(name.Name, out var previous) && previous != path)
                throw new InvalidOperationException($"duplicate mod assembly identity {name.Name}: {previous} vs {path}");
            return existing;
        }
        var runtimeRoot = Environment.GetEnvironmentVariable("GGBH_RUNTIME_ROOT") ?? AppContext.BaseDirectory;
        var helperFile = Path.Combine(runtimeRoot, "BridgeCompat.dll");
        var loadPath = path;
        Assembly helper = null;
        if (File.Exists(helperFile))
        {
            helper = context.Assemblies.FirstOrDefault(a => a.GetName().Name == "BridgeCompat")
                ?? context.LoadFromAssemblyPath(helperFile);
            // 不能用 SHA256：Android + Mono host 下会走 OpenSSL shim，找不到 libssl 直接 abort。
            // cache key 用「长度 + 写入时间 + helper 长度」，足够区分内容变化。
            var fi = new FileInfo(path); var hfi = new FileInfo(helperFile);
            var digest = fi.Length.ToString("x") + "-" + fi.LastWriteTimeUtc.Ticks.ToString("x");
            var helperDigest = hfi.Length.ToString("x") + "-" + hfi.LastWriteTimeUtc.Ticks.ToString("x");
            var cache = Path.Combine(runtimeRoot, "compat-cache", "rules-v2-" + helperDigest[..16], digest);
            Directory.CreateDirectory(cache);
            loadPath = Path.Combine(cache, Path.GetFileName(path));
            var rewriter = helper.GetType("GGBH.Compat.CompatRewriter", throwOnError: true);
            var result = rewriter.GetMethods(BindingFlags.Public | BindingFlags.Static).First(m => m.Name == "Rewrite")
                .Invoke(null, new object[] { path, loadPath, Path.Combine(runtimeRoot, "interop"), path, null });
            Status.Log("rewrote code dependency: " + Path.GetFileName(path) + " => " + result);
        }
        var assembly = context.LoadFromAssemblyPath(loadPath);
        LoadedSources[name.Name] = path;
        SourcePaths[assembly] = path;
        if (!Loaded.Contains(assembly)) Loaded.Add(assembly);
        helper?.GetType("GGBH.Compat.GameApi", throwOnError: true)
            .GetMethod("RegisterSource", BindingFlags.Public | BindingFlags.Static)
            .Invoke(null, new object[] { assembly, path });
        return assembly;
    }

    private static Assembly ResolveFrom(string dir, string name)
    {
        try
        {
            var simple = new AssemblyName(name).Name;
            var hit = Directory.GetFiles(dir, simple + ".dll", SearchOption.AllDirectories).FirstOrDefault();
            if (hit == null) return null;
            return LoadAdapted(hit);
        }
        catch { return null; }
    }
}
