using System.Reflection;
using HarmonyLib;

namespace GGBH.Compat;

/// <summary>
/// Auto-creates luck rows for ids a Mod references but neither ships nor finds in this build.
///
/// Why this exists: MOD_Tc85Yz keeps its luck ids as compile-time constants (Constants.Luck —
/// Raped = -406173830, the five EvilFallLevel ids, pregnancy ids …) but its RoleCreateFeature only
/// ships four rows, and this game build has no row for the rest. UnitActionLuckAdd for an unknown
/// id silently does nothing, so the luck never appears and Mod code that later calls HasLuck()
/// on the same id never fires.
///
/// Instead of a fixed list, every missing id is filled in on demand: the row is cloned from a real
/// postnatal luck so icon, grade, duration and weight stay valid, and only id / name / tips differ.
/// </summary>
internal static class EvilLuckFix
{
    private const int TemplateId = 527000000; // "雏妓" — a real, working postnatal luck

    // Names taken from the Mod's own Constants.Luck so the panel reads correctly instead of
    // showing a bare id. Anything not listed falls back to a neutral label.
    private static readonly Dictionary<int, string> KnownNames = new()
    {
        [-406173830] = "残花败柳",
        [-527021125] = "处子之身",
        [-527021126] = "阉人",
        [-1019384845] = "性奴",
        [582935472] = "天生性奴",
        [-1419630244] = "人尽可夫",
        [744093962] = "有孕",
        [-1782743473] = "流产",
        [-1579511927] = "堕胎",
        [321486433] = "避孕",
        [-336709509] = "不孕",
        [10100] = "一尸两命",
        [-748164927] = "子嗣",
        [-2040743491] = "极速生长",
        [-1892102884] = "泌乳",
        [-523596344] = "淫荡",
        [1840247464] = "好色",
        [1561118811] = "堕落愿望",
        [-629032638] = "堕落·一级",
        [-593851244] = "堕落·二级",
        [604486182] = "堕落·三级",
        [920354678] = "堕落·四级",
        [-1306624676] = "堕落·五级",
        [1363739398] = "百人斩",
        [1511891858] = "千人斩",
        [527000000] = "雏妓"
    };

    // Optional per-id overrides so a name/tip can be supplied without rebuilding the loader.
    // File: ModBridge/luck-names.json  ->  { "222762150": { "name": "…", "tips": "…" } }
    private static readonly Dictionary<int, (string Name, string Tips)> Overrides = new();
    private static bool overridesLoaded;

    private static bool applied;
    private static bool enabled;
    private static readonly HashSet<int> Created = new();
    private static readonly HashSet<int> Pending = new();
    private static ConfRoleCreateFeatureItem? template;

    internal static void Install()
    {
        var root = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
        enabled = !string.IsNullOrEmpty(root) && File.Exists(Path.Combine(root, "ModBridge", "evil-luck.on"));
        if (!enabled) return;
        try
        {
            HookLuckAction();
            GameApi.Log("luck autofill armed (unknown ids are generated on demand)");
        }
        catch (Exception e) { GameApi.Log("luck autofill hook failed: " + e.GetType().Name + ": " + e.Message); }
    }

    /// <summary>Called from the NPC panel hook for the ids the Mod's own tables list up front.</summary>
    internal static void EnsureApplied()
    {
        if (!enabled || applied) return;
        applied = true;
        foreach (var id in Pending.ToArray()) { Pending.Remove(id); EnsureLuck(id); }
        foreach (var id in KnownNames.Keys) EnsureLuck(id);
        GameApi.Log($"luck autofill primed: {Created.Count} rows");
    }

    /// <summary>Ensures a row exists for this id; safe to call repeatedly.</summary>
    internal static bool EnsureLuck(int id)
    {
        if (!enabled) return false;
        if (Created.Contains(id)) return true;
        try
        {
            var table = g.conf.roleCreateFeature;
            if (table == null) return false;
            ConfBaseItem existing;
            if (table.allConfDic.TryGetValue(id, out existing) && existing != null) { Created.Add(id); return true; }
            var from = ResolveTemplate(table);
            if (from == null)
            {
                // Table rows are still being imported at this point; keep the id so the caller does
                // not drop it, and create the row once a template exists.
                Pending.Add(id);
                GameApi.Log("luck autofill: deferred " + id + " (no template yet)");
                return true;
            }
            LoadOverrides();
            string name, tips;
            if (Overrides.TryGetValue(id, out var named)) { name = named.Name; tips = named.Tips; }
            else if (KnownNames.TryGetValue(id, out var known)) { name = known; tips = known!; }
            else { name = "外来气运·" + id; tips = $"外部气运 {id}（可在 luck-names.json 中命名）"; }
            table.AddItem(new ConfRoleCreateFeatureItem(id, from.type, from.group, from.level,
                from.duration, from.refreshType, from.conceal,
                name, "0", tips, from.iconAndDesc, from.lockLuck, tips,
                from.weight, from.globalMax));
            Created.Add(id);
            GameApi.Log($"luck autofill: created {id} name={name}");
            return true;
        }
        catch (Exception e) { GameApi.Log("luck autofill failed for " + id + ": " + e.GetType().Name + ": " + e.Message); return false; }
    }

    private static void LoadOverrides()
    {
        if (overridesLoaded) return;
        overridesLoaded = true;
        try
        {
            var root = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
            if (string.IsNullOrEmpty(root)) return;
            var path = Path.Combine(root, "ModBridge", "luck-names.json");
            if (!File.Exists(path)) return;
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path),
                new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
            foreach (var entry in document.RootElement.EnumerateObject())
            {
                if (!int.TryParse(entry.Name, out var id)) continue;
                var name = entry.Value.TryGetProperty("name", out var n) ? n.GetString() : null;
                var tips = entry.Value.TryGetProperty("tips", out var t) ? t.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name))
                    Overrides[id] = (name!, tips ?? name!);
            }
            GameApi.Log($"luck names: {Overrides.Count} overrides loaded");
        }
        catch (Exception e) { GameApi.Log("luck names failed: " + e.GetType().Name + ": " + e.Message); }
    }

    // Falls back to any existing row so an early import still gets a valid template.
    private static ConfRoleCreateFeatureItem? ResolveTemplate(ConfBase roleCreateFeature)
    {
        if (template != null) return template;
        var table = g.conf.roleCreateFeature;
        if (table == null) return null;
        template = table.GetItem(TemplateId) ?? table.GetItem(-2040743491);
        if (template != null) return template;
        foreach (var pair in table.allConfDic)
        {
            var candidate = table.GetItem(pair.Key);
            if (candidate != null) { template = candidate; return template; }
        }
        return null;
    }

    // The game resolves the row when the action runs; creating it first turns a silent no-op into
    // a working luck, and also fixes Mod code that later asks HasLuck on the same id.
    private static void HookLuckAction()
    {
        var type = AccessTools.TypeByName("UnitActionLuckAdd");
        if (type == null) { GameApi.Log("luck autofill: UnitActionLuckAdd missing"); return; }
        var target = AccessTools.Method(type, "OnCreate");
        if (target == null) { GameApi.Log("luck autofill: OnCreate missing"); return; }
        var harmony = new Harmony("GGBH.Bridge.LuckAutofill");
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(EvilLuckFix), nameof(BeforeOnCreate)),
            postfix: new HarmonyMethod(typeof(EvilLuckFix), nameof(AfterOnCreate)));
        GameApi.Log("luck autofill: hooked UnitActionLuckAdd.OnCreate");
    }

    // Pure marker lucks: one entry is enough, and the Mod re-adds them on every action. The game
    // does not de-duplicate, so repeated events stack identical rows in the panel.
    private static readonly HashSet<int> Markers = new()
    {
        -406173830, -1306624676, 920354678, 604486182, -593851244, -629032638,
        -527021125, -1019384845, 582935472, -1419630244, 1363739398, 1511891858
    };

    private static bool SkipDuplicate(UnitActionLuckAdd __instance)
    {
        try
        {
            var id = __instance.id;
            if (!Markers.Contains(id) && KnownNames.ContainsKey(id)) return false;
            var unit = __instance.unit;
            if (unit == null) return false;
            if (unit.GetLuck(id) == null) return false;
            GameApi.Log($"luck action id={id} skipped=duplicate");
            return true;
        }
        catch { return false; }
    }

    private static bool BeforeOnCreate(UnitActionLuckAdd __instance)
    {
        if (SkipDuplicate(__instance)) return false;
        try
        {
            var id = __instance.id;
            if (id == 0) return true;
            ConfBaseItem existing;
            var present = g.conf.roleCreateFeature.allConfDic.TryGetValue(id, out existing) && existing != null;
            if (!present)
            {
                EnsureLuck(id);
                present = g.conf.roleCreateFeature.allConfDic.TryGetValue(id, out existing) && existing != null;
            }
            if (Verbose(id)) GameApi.Log($"luck action id={id} row={present}");
            return true;
        }
        catch (Exception e) { GameApi.Log("luck action prefix failed: " + e.GetType().Name + ": " + e.Message); return true; }
    }

    // Confirms whether the action actually attached the luck, which separates "row missing" from
    // "action ran but the game rejected it".
    private static void AfterOnCreate(UnitActionLuckAdd __instance)
    {
        try
        {
            var id = __instance.id;
            if (id == 0 || !Verbose(id)) return;
            var unit = __instance.unit;
            if (unit == null) { GameApi.Log($"luck action id={id} result=no-unit"); return; }
            var luck = unit.GetLuck(id);
            GameApi.Log($"luck action id={id} result={(luck != null ? "attached" : "missing-after")}");
        }
        catch (Exception e) { GameApi.Log("luck action postfix failed: " + e.GetType().Name + ": " + e.Message); }
    }

    private static bool Verbose(int id) => id == -406173830 || KnownNames.ContainsKey(id) && id != 527000000;
}
