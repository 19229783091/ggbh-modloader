using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using UnityEngine.UI;

namespace GGBH.Compat;

// Source implementation against public interop metadata; no private Bridge binary dependency.
public static class GameApi
{
    private static readonly ConditionalWeakTable<Assembly, SourcePath> Sources = new();
    private static readonly object SourcesGate = new();
    private sealed class SourcePath { internal string Value = ""; }
    public static void RegisterSource(Assembly assembly, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(assembly); ArgumentNullException.ThrowIfNull(sourcePath);
        lock (SourcesGate) { Sources.Remove(assembly); Sources.Add(assembly, new SourcePath { Value = Path.GetFullPath(sourcePath) }); }
    }
    public static string SourceLocation(Assembly assembly) => Sources.TryGetValue(assembly, out var source) ? source.Value : assembly.Location;
    public static void Log(string message) => Console.WriteLine(message ?? "");
    public static T Load<T>(ResMgr self, string path) where T : UnityEngine.Object => self.Load<T>(path, true);
    public static UnityEngine.Object Load(ResMgr self, string path) => self.Load(path, true);
    public static ModelRenderTexture CreateModelTexture(GameObject model, RawImage target, Vector2 size) => new(model, target, size, true, true);
    public static ModelRenderTexture CreateModelTextureSized(GameObject model, int width, int height, Vector2 size, Transform parent) => new(model, width, height, size, parent, true, true);
    public static TimerMgr GetTimer() => g.timer.Cast<TimerMgr>();
    public static TimerMgr GetSceneTimer(SceneBase self) => self.timer.Cast<TimerMgr>();

    // Getter names remain old strings as in original compatibility evidence. Only
    // known getters whose Android return is UInt64 may be rewritten to this API.
    public static string GetGameEventName(string name) => EGameType.E + name;
    public static string GetBattleEventName(string name) => EBattleType.E + name;

    // A dynamic event cannot be reconstructed by concatenating a getter name.
    // Preserve the exact Android event ID in a reserved string, and decode it at
    // the string event boundary. Ordinary strings use the game's hash function.
    private const string IdPrefix = "\u001eGGBH.Compat/EventId/v1:";
    public static string OneOpenUIEnd(UIType.UITypeBase ui) => IdPrefix + EGameType.OneOpenUIEnd(ui).ToString("x16", CultureInfo.InvariantCulture);
    public static ulong EventId(EventsMgr self, string name)
    {
        if (name != null && name.StartsWith(IdPrefix, StringComparison.Ordinal))
        {
            var hex = name.AsSpan(IdPrefix.Length);
            if (hex.Length != 16 || !ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id))
                throw new FormatException("Malformed BridgeCompat event ID");
            return id;
        }
        return self.EventStrToUlong(name);
    }
    public static void EventsOn(EventsMgr self, string name, Il2CppSystem.Action action, int order, bool mainThread) => self.On(EventId(self, name), action, order, mainThread);
    public static void EventsOnData(EventsMgr self, string name, Il2CppSystem.Action<ETypeData> action, int order, bool mainThread) => self.On(EventId(self, name), action, order, mainThread);
    public static bool EventsOff(EventsMgr self, string name, Il2CppSystem.Action action) => self.Off(EventId(self, name), action);
    public static bool EventsOffData(EventsMgr self, string name, Il2CppSystem.Action<ETypeData> action) => self.Off(EventId(self, name), action);
    public static bool EventsOffAll(EventsMgr self, string name) => self.Off(EventId(self, name));
    public static void EventsEmit(EventsMgr self, string name, ETypeData data) => self.Emit(EventId(self, name), data);

    // --------------------------------------------------------------- Fatury
    // Fatury 的 UI 代码用 transform.Find("Root/btnGroup/G:btnThanks") 去克隆「鸣谢」
    // 按钮来生成自己的入口。Android 的 UILogin 层级里没有 G: 前缀的节点，Find 返回
    // null，紧接着 Instantiate(null).gameObject 就 NPE，整个 Postfix 中断，按钮消失。
    // 原版 CompatRewriter 把 Fatury.* 里所有 Transform.Find(string) 重写到这个方法：
    // 先照常 Find，失败再退回 UILoginBase 的字段。
    public static Transform FindFaturyTransform(Transform self, string path)
    {
        if (self == null) return null;
        var found = self.Find(path);
        if (found != null) return found;
        var ui = self.GetComponent<UILogin>();
        if (ui != null)
        {
            if (path == "Root/btnGroup/G:btnThanks") return ui.btnThanks.transform;
            if (path == "Root") return self;
        }
        return found;
    }

    public static ModMgr.ModLoadData GetActiveModOrder(ModMgr manager)
    {
        var result = new ModMgr.ModLoadData { mods = new Il2CppSystem.Collections.Generic.List<ModMgr.ModLoadData.Item>() };
        var paths = manager.allModPaths;
        for (var i = 0; i < paths.Count; i++)
            result.mods.Add(new ModMgr.ModLoadData.Item { modFolderName = Path.GetFileName(paths[i].t2.TrimEnd('/', '\\')), isLoad = true });
        return result;
    }

    // Our native host supplies the export root directly; original host supplies its parent.
    private static string ExportRoot()
    {
        var root = Path.GetFullPath(Environment.GetEnvironmentVariable("GGBH_MOD_ROOT")
            ?? throw new InvalidOperationException("GGBH_MOD_ROOT unset"));
        return Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)) == "ModExportData"
            ? root : Path.Combine(root, "ModExportData");
    }

    public static string GetFaturyContentHome(string folder)
    {
        var root = ExportRoot();
        var candidate = folder == "2814703549" ? g.mod.GetModPathRoot("q9CYCo") : Path.Combine(root, folder ?? "");
        candidate = Path.GetFullPath(candidate);
        var relative = Path.GetRelativePath(root, candidate);
        if (string.IsNullOrEmpty(folder) || relative == "." || relative == ".." || Path.IsPathRooted(relative)
            || relative.IndexOfAny(new[] { '/', '\\' }) >= 0)
            throw new IOException("Fatury content folder outside active Mod exports");
        return Path.Combine(candidate, "ModAssets", "Fatury");
    }

    public static string GetFaturyAssetsHome() => Path.Combine(g.mod.GetModPathRoot("q9CYCo"), "ModAssets");
    public static T LoadFaturyTemplate<T>(string path) where T : UnityEngine.Object => FaturyResources.LoadTemplate<T>(path);
    public static void InstallFatury(Assembly assembly) => FaturyResources.Install(assembly);
    public static void InstallBundleRoute() => BundleRoute.Install();
    public static void InstallModTableHooks() => ModTableHooks.Install();
    public static void RunModConfigImport() => ModConfigImporter.Run();
    public static void InstallWorldDiagnostics() => WorldDiagnostics.Install();
    public static void InstallHarmonyTolerance() => HarmonyTolerance.Install();
    public static void InstallNpcInfoProbe() => NpcInfoProbe.Install();
    public static void AfterModsLoaded() { NpcInfoProbe.AfterModsLoaded(); WorldStageProbe.AfterModsLoaded(); ModTableHooks.NormalizeLuckRows(); DramaOptionMerge.Apply(); }
    public static void InstallWorldStageProbe() => WorldStageProbe.Install();
    public static void InstallNpcCreation() => NpcCreationScheduling.Install();
    public static void InstallEvilLuckFix() => EvilLuckFix.Install();
    public static void ApplyEvilLuck() => EvilLuckFix.EnsureApplied();

    // This build exposes WorldUnitMgr.allUnits as a ConcurrentDictionary, while the Mod iterates
    // the old Dictionary-shaped allUnit. Rebuild the expected shape so downstream IL stays valid.
    public static Il2CppSystem.Collections.Generic.Dictionary<string, WorldUnitBase> GetAllUnitsSafe(WorldUnitMgr self)
    {
        var result = new Il2CppSystem.Collections.Generic.Dictionary<string, WorldUnitBase>();
        if (self == null) return result;
        Il2CppSystem.Collections.Generic.List<WorldUnitBase> units;
        try { units = self.GetUnits(true); } catch { return result; }
        if (units == null) return result;
        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (unit != null) result.Add(i.ToString(), unit);
        }
        return result;
    }

    // Null-safe Unity UI shims. A Mod written against another prefab layout assumes a Text/Image
    // sits at a fixed child index; here those lookups return null and the next callvirt throws,
    // aborting the whole method. Each helper keeps the instance+args stack shape of the original.
    public static Transform GetChildSafe(Transform self, int index)
    { try { return self == null ? null : self.GetChild(index); } catch { return null; } }

    public static GameObject GetGameObjectSafe(Component self) => self == null ? null : self.gameObject;

    public static void SetActiveSafe(GameObject self, bool value)
    { try { if (self != null) self.SetActive(value); } catch { } }

    public static void SetNameSafe(UnityEngine.Object self, string value)
    { try { if (self != null) self.name = value; } catch { } }

    public static void SetTextSafe(UnityEngine.UI.Text self, string value)
    { try { if (self != null) self.text = value; } catch { } }

    public static void SetSpriteSafe(UnityEngine.UI.Image self, Sprite value)
    { try { if (self != null) self.sprite = value; } catch { } }

    public static void SetNativeSizeSafe(UnityEngine.UI.Image self)
    { try { self?.SetNativeSize(); } catch { } }

    public static UnityEngine.UI.Button.ButtonClickedEvent GetOnClickSafe(UnityEngine.UI.Button self) => self?.onClick;

    public static void AddListenerSafe(UnityEngine.Events.UnityEvent self, UnityEngine.Events.UnityAction action)
    { try { self?.AddListener(action); } catch { } }

    public static T GetComponentInChildrenSafe<T>(GameObject self) where T : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
    { try { return self == null ? null : self.GetComponentInChildren<T>(); } catch { return null; } }

    public static T GetComponentSafe<T>(Component self) where T : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
    {
        if (self == null) return null;
        try
        {
            var direct = self.GetComponent<T>();
            if (direct != null) return direct;
        }
        catch { }
        try { return self.GetComponentInChildren<T>(); } catch { return null; }
    }

    public static GameObject NullGameObject(object self) => null;

    // ConfRoleDressEx.GetItem(int) is gone in this build; ConfRoleDress.GetDressItem(id, sex) is
    // the equivalent lookup, so the Mod's call is served from there.
    public static ConfRoleDressItem DressItemSafe(int id)
    {
        try
        {
            var list = g.conf.roleDress.GetDressItem(id, "");
            return list != null && list.Count > 0 ? list[0] : null;
        }
        catch { return null; }
    }

    public static UnityEngine.UI.Button NullButton(object self) => null;
    public static UnityEngine.UI.Text NullText(object self) => null;

    public static T AddComponentSafe<T>(GameObject self) where T : Component
    { try { return self == null ? null : self.AddComponent<T>(); } catch { return null; } }


    /// <summary>当前激活的 Mod 目录（ModExportData 下唯一的 MB_*）。</summary>
    public static string ActiveModRoot()
    {
        var modRoot = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
        if (string.IsNullOrEmpty(modRoot)) return null;
        var export = Path.Combine(modRoot, "ModExportData");
        if (!Directory.Exists(export)) return null;
        var dirs = Directory.GetDirectories(export, "MB_*");
        return dirs.Length == 1 ? dirs[0] : null;
    }
}
