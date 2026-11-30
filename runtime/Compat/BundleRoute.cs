using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace GGBH.Compat;

/// <summary>Prepared cache + original ModABMgr manifest/dependency/resource loading chain.</summary>
internal static class BundleRoute
{
    private sealed class Record
    {
        public string Relative { get; set; } = "";
        public string CacheFile { get; set; } = "";
        public long SourceLength { get; set; }
        public long OutputLength { get; set; }
        public Report? Report { get; set; }
    }
    private sealed class Report { public int Version { get; set; } }
    private sealed class Index
    {
        public int Version { get; set; }
        public string ModID { get; set; } = "";
        public List<Record> Files { get; set; } = new();
    }
    private static readonly Dictionary<string, Dictionary<string, Record>> Loaded = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Hits = new(StringComparer.Ordinal);
    private static readonly Dictionary<IntPtr, AssetBundle> Manifests = new();
    private static readonly HashSet<string> ResourceHits = new(StringComparer.OrdinalIgnoreCase);
    private static string? activeRoot;
    private static string? cacheRoot;
    private static IntPtr indexedList;
    private static int indexedCount = -1;

    internal static void Install()
    {
        if (activeRoot != null) return;
        var root = Path.GetFullPath(Environment.GetEnvironmentVariable("GGBH_MOD_ROOT") ?? ".");
        activeRoot = (Path.GetFileName(root.TrimEnd('/')) == "ModExportData" ? root : Path.Combine(root, "ModExportData")).TrimEnd('/') + "/";
        cacheRoot = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("GGBH_RUNTIME_ROOT") ?? AppContext.BaseDirectory, "..", "prepared-bundles"));
        var harmony = new Harmony("GGBH.Bridge.BundleRoute");
        var count = 0;
        foreach (var name in new[] { "LoadFromFile_Internal", "LoadFromFileAsync_Internal" })
        {
            var target = AccessTools.Method(typeof(AssetBundle), name, new[] { typeof(string), typeof(uint), typeof(ulong) });
            if (target == null) continue;
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(BundleRoute), nameof(FilePath)));
            count++;
        }
        foreach (var name in new[] { "LoadFromFile", "LoadFromFileAsync" })
        {
            var target = AccessTools.Method(typeof(AssetBundle), name, new[] { typeof(string) });
            if (target == null) continue;
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(BundleRoute), nameof(SimpleFilePath)));
            count++;
        }
        var dependency = AccessTools.Method(typeof(ModABMgr), "LoadOneAB");
        if (dependency != null) harmony.Patch(dependency, prefix: new HarmonyMethod(typeof(BundleRoute), nameof(TrackDependency)));
        foreach (var name in new[] { "LoadAsync", "LoadAsyncQuality" })
        {
            var target = AccessTools.Method(typeof(ResMgr), name, new[] { typeof(string), typeof(Il2CppSystem.Action<UObject>) });
            if (target != null) harmony.Patch(target, prefix: new HarmonyMethod(typeof(BundleRoute), nameof(ResourceAsync)) { priority = 800 });
        }
        GameApi.Log($"bundle route v7 installed; file patches={count}; TrackDependency={dependency != null}; root={activeRoot}");
        Reindex();
    }

    private static void Reindex()
    {
        var list = g.mod?.modAB;
        if (list == null || indexedList == list.Pointer && indexedCount == list.Count) return;
        for (var i = 0; i < list.Count; i++)
        {
            var data = list[i];
            var root = Path.Combine(data.abMgr.abRootPath, "ab");
            if (!Directory.Exists(root)) continue;
            var added = 0;
            foreach (var source in Directory.EnumerateFiles(root, "*.ab", SearchOption.AllDirectories))
            {
                var key = Path.GetRelativePath(root, source).Replace('\\', '/')[..^3].ToLowerInvariant();
                if (data.allABPath.ContainsKey(key)) continue;
                data.allABPath[key] = key;
                added++;
            }
            GameApi.Log($"mod resource aliases added={added}; keys={data.allABPath.Count}; root={root}");
        }
        indexedList = list.Pointer;
        indexedCount = list.Count;
    }

    private static ModABMgr? FindManager(string input, out string path)
    {
        path = input?.Replace('\\', '/').TrimStart('/') ?? "";
        if (path.Length == 0 || path.Split('/').Contains("..", StringComparer.Ordinal)) return null;
        Reindex();
        var key = path.ToLowerInvariant();
        var list = g.mod?.modAB;
        if (list == null) return null;
        for (var i = 0; i < list.Count; i++) if (list[i].allABPath.ContainsKey(key)) return list[i].abMgr;
        return null;
    }

    private static void EnsureManifest(ModABMgr manager)
    {
        if (manager._assetBundleManifest != null) return;
        var source = Path.Combine(manager.abRootPath, "AssetBundle");
        if (!Manifests.TryGetValue(manager.Pointer, out var bundle) || bundle == null)
        {
            bundle = AssetBundle.LoadFromFile(Prepare(source));
            if (bundle == null) throw new InvalidDataException("Prepared manifest bundle returned null: " + source);
            Manifests[manager.Pointer] = bundle;
        }
        var manifest = bundle.LoadAsset<AssetBundleManifest>("AssetBundleManifest");
        if (manifest == null) throw new InvalidDataException("AssetBundleManifest missing: " + source);
        manager._assetBundleManifest = manifest;
        GameApi.Log("Mod manifest initialized: " + source);
    }

    private static void TrackDependency(ModABMgr __instance, string __0, ref Il2CppSystem.Action<AssetBundle> __2)
    {
        if (string.IsNullOrEmpty(__0) || !__0.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)) return;
        var root = Path.GetFullPath(__instance.abRootPath).TrimEnd('/') + "/";
        if (activeRoot == null || !root.StartsWith(activeRoot, StringComparison.Ordinal)) return;
        var dictionary = __instance.allAB;
        var callback = __2;
        var key = __0;
        __2 = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<AssetBundle>>((Action<AssetBundle>)(bundle =>
        {
            if (bundle != null) dictionary[key] = bundle;
            GameApi.Log($"Mod dependency retained: {key}; loaded={bundle != null}");
            callback?.Invoke(bundle);
        }));
    }

    // The native generic load entry is shared by GameObject/Object/Sprite on this build.
    // Return the game's object, without guessing a specialization from its MethodInfo return wrapper.
    internal static bool TryLoadResource(string input, bool spriteRequested, out UObject value)
    {
        value = null!;
        var manager = FindManager(input, out var path);
        if (manager == null) return false;
        EnsureManifest(manager);
        value = manager.LoadAB<UObject>(path);
        if (value == null) throw new InvalidDataException("ModABMgr resource returned null: " + path);
        if (ResourceHits.Add(path))
        {
            var go = value.TryCast<GameObject>();
            GameApi.Log($"Mod bundle resource loaded: {path}; nativeType={value.GetIl2CppType().FullName}; GameObject={go != null}");
            if (go != null)
            {
                var renderers = go.GetComponentsInChildren<SpriteRenderer>(true);
                for (var i = 0; i < renderers.Length; i++)
                {
                    var r = renderers[i];
                    GameApi.Log($"Mod sprite renderer: {path}; node={r.name}; sprite={r.sprite != null}; texture={r.sprite?.texture != null}; size={r.sprite?.texture?.width}x{r.sprite?.texture?.height}");
                }
            }
        }
        return true;
    }

    private static bool ResourceAsync(string __0, Il2CppSystem.Action<UObject> __1)
    {
        if (__1 == null) return true;
        var manager = FindManager(__0, out var path);
        if (manager == null) return true;
        EnsureManifest(manager);
        var callback = __1;
        manager.LoadABAsync<UObject>(path, DelegateSupport.ConvertDelegate<Il2CppSystem.Action<UObject>>((Action<UObject>)(value =>
        {
            GameApi.Log($"Async Mod bundle resource loaded: {path}; object={value != null}");
            callback.Invoke(value);
        })));
        return false;
    }

    private static void FilePath(ref string __0, uint __1, ulong __2)
    {
        if (string.IsNullOrEmpty(__0) || __0.StartsWith("jar:", StringComparison.Ordinal)) return;
        var full = Path.GetFullPath(__0);
        if (activeRoot == null || !full.StartsWith(activeRoot, StringComparison.Ordinal)) return;
        full = ResolveCase(full);
        if (!File.Exists(full)) throw new FileNotFoundException("Mod bundle source missing", full);
        if (__1 != 0 || __2 != 0) throw new NotSupportedException("Mod bundle CRC/offset loading needs verification");
        __0 = Prepare(full);
    }
    private static void SimpleFilePath(ref string __0) => FilePath(ref __0, 0, 0);

    private static string ResolveCase(string path)
    {
        if (File.Exists(path)) return path;
        if (activeRoot == null || !path.StartsWith(activeRoot, StringComparison.Ordinal)) return path;
        var cursor = activeRoot.TrimEnd('/');
        foreach (var segment in Path.GetRelativePath(activeRoot, path).Split('/'))
        {
            var direct = Path.Combine(cursor, segment);
            if (File.Exists(direct) || Directory.Exists(direct)) { cursor = direct; continue; }
            if (!Directory.Exists(cursor)) return path;
            var matches = Directory.EnumerateFileSystemEntries(cursor).Where(p => string.Equals(Path.GetFileName(p), segment, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) throw new IOException("Ambiguous or missing Mod path segment: " + direct);
            cursor = matches[0];
        }
        return cursor;
    }

    internal static string Prepare(string source)
    {
        source = ResolveCase(Path.GetFullPath(source));
        if (activeRoot == null || cacheRoot == null || !source.StartsWith(activeRoot, StringComparison.Ordinal)) throw Missing(source);
        var relative = Path.GetRelativePath(activeRoot, source).Replace('\\', '/');
        var slash = relative.IndexOf('/');
        if (slash < 0 || !relative.StartsWith("MB_", StringComparison.Ordinal)) throw Missing(source);
        var id = relative[3..slash];
        if (id.Length != 64 || id.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))) throw Missing(source);
        if (!Loaded.TryGetValue(id, out var map))
        {
            var ready = Path.Combine(cacheRoot, "v1", id, "ready.json");
            var index = JsonSerializer.Deserialize<Index>(File.ReadAllText(ready));
            if (index == null || index.Version != 1 || index.ModID != id) throw Missing(source);
            map = new Dictionary<string, Record>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in index.Files)
            {
                if (record.Report?.Version != 1 || !map.TryAdd(record.Relative, record)) throw Missing(source);
            }
            Loaded[id] = map;
        }
        if (!map.TryGetValue(relative[(slash + 1)..], out var hit)) throw Missing(source);
        var filesRoot = Path.GetFullPath(Path.Combine(cacheRoot, "v1", id, "files")) + "/";
        var prepared = Path.GetFullPath(Path.Combine(filesRoot, hit.CacheFile));
        if (!prepared.StartsWith(filesRoot, StringComparison.Ordinal) || !File.Exists(prepared)
            || new FileInfo(source).Length != hit.SourceLength || new FileInfo(prepared).Length != hit.OutputLength) throw Missing(source);
        if (Hits.Add(prepared)) GameApi.Log("prepared bundle cache hit: " + relative[(slash + 1)..]);
        return prepared;
    }
    private static IOException Missing(string source) => new("Mod resource preparation incomplete: " + source);
}
