using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace GGBH.Compat;

/// <summary>
/// Reconstruction of the NPC info panel decorations for MOD_Tc85Yz on this game build.
///
/// The Mod assumes an older prefab layout: it clones goGroupRoot's first child and writes into
/// child 0 / child 2 of the clone. In this build child 0 is G:goAppellationLuck (an icon group
/// with 2 children, no Text anywhere) and index 2 does not exist, so no value can ever render.
/// The whole subtree contains no node with Text at child 0 and child 2.
///
/// Instead we clone a real text row (G:textStand1), place it under the UnitInfo group and fill it
/// with the Mod's own formatters (EvilFall.GetEvilFallLevelFormatter / SexStatistics), so the
/// numbers come from the Mod while the widget comes from this build's prefab.
///
/// Buttons: the Mod instantiates goButton1 under goGrid2, but one of its paths never calls
/// SetActive(true), so a clone can inherit the template's hidden state. We flip those children on.
///
/// Enabled when ModExportData/ModBridge/npc-info-probe.on exists.
/// </summary>
internal static class NpcInfoProbe
{
    private static bool installed;
    private static bool drawRow;
    private static int reports;
    private static int dumps;
    private static object row;
    private static object pendingInstance;
    private static bool scheduled;
    private static string rowText = "";

    internal static void Install()
    {
        if (installed) return;
        installed = true;
        try
        {
            var root = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
            var marker = string.IsNullOrEmpty(root) ? null : Path.Combine(root, "ModBridge", "npc-info-probe.on");
            var verbose = marker != null && File.Exists(marker);
            drawRow = marker == null || !File.Exists(Path.Combine(root, "ModBridge", "npc-row.off"));
            var type = AccessTools.TypeByName("UINPCInfoUnitInfo") ?? AccessTools.TypeByName("UINPCInfoBase/UnitInfo");
            if (type == null) { GameApi.Log("npc info shim: target type missing"); return; }
            var target = AccessTools.Method(type, "UpdateUI");
            if (target == null) { GameApi.Log("npc info shim: UpdateUI missing on " + type.FullName); return; }
            var harmony = new Harmony("GGBH.Bridge.NpcInfoShim");
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(NpcInfoProbe), nameof(After)) { priority = Priority.Low });
            GameApi.Log("npc info shim installed on " + type.FullName + ".UpdateUI; verbose=" + verbose + "; drawRow=" + drawRow);
        }
        catch (Exception e) { GameApi.Log("npc info shim failed: " + e); }
    }

    /// <summary>Called once after all code Mods finished initializing, so their types exist.</summary>
    internal static void AfterModsLoaded()
    {
        try
        {
            var handler = AccessTools.Method(AccessTools.TypeByName("MOD_Tc85Yz.EvilFall.EvilFall"), "HandleNpcShowEvilFall");
            if (handler == null) { GameApi.Log("npc info shim: handler type not found after mod load"); return; }
            new Harmony("GGBH.Bridge.NpcInfoShim.Handler").Patch(handler, finalizer: new HarmonyMethod(typeof(NpcInfoProbe), nameof(Finalizer)));
            GameApi.Log("npc info shim: handler finalizer attached to " + handler.DeclaringType?.FullName + "." + handler.Name);
            var root = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
            var scanMarker = string.IsNullOrEmpty(root) ? null : Path.Combine(root, "ModBridge", "luck-scan.on");
            if (scanMarker != null && File.Exists(scanMarker)) InspectLuckIds();
        }
        catch (Exception e) { GameApi.Log("npc info shim: handler attach failed: " + e.Message); }
    }

    // The Mod inlines its luck ids as compile-time constants. If this build's tables do not
    // contain them, UnitActionLuckAdd silently does nothing — which is exactly the "no 残花败柳"
    // symptom. Resolve each id against every config table to learn what it points at here.
    private static void InspectLuckIds()
    {
        try
        {
            var table = g.conf.roleCreateFeature;
            if (table == null) { GameApi.Log("luck scan: RoleCreateFeature missing"); return; }
            // Ids referenced by the imported ModNpcAddWorld rows (bornLuck / addLuck).
            var probe = new[] { -685139264, 379794715, 2003, 1466817601, 1873061893, 1039267105,
                -615383154, 222762150, 1426, 2010, 1409, 2204, 1408, 1523, 1524, 2103 };
            foreach (var id in probe)
            {
                ConfBaseItem raw;
                if (!table.allConfDic.TryGetValue(id, out raw) || raw == null) { GameApi.Log($"luck {id}: absent"); continue; }
                var item = table.GetItem(id);
                GameApi.Log($"luck {id}: name={item?.name} effect={item?.effect} type={item?.type} level={item?.level}");
            }
            var hits = 0;
            var rows = 0;
            foreach (var pair in table.allConfDic)
            {
                rows++;
                var item = table.GetItem(pair.Key);
                if (item == null) continue;
                var name = item.name ?? "";
                if (!name.Contains("残花") && !name.Contains("败柳") && !name.Contains("堕落")) continue;
                GameApi.Log($"luck name hit: id={pair.Key} name={name} effect={item.effect}");
                if (++hits >= 20) break;
            }
            GameApi.Log($"luck scan done: rows={rows} hits={hits}");
        }
        catch (Exception e) { GameApi.Log("luck scan failed: " + e.GetType().Name + ": " + e.Message); }
    }

    // String members surface as properties in Il2CppInterop; reading only fields yields blanks.
    private static string Describe(object item)
    {
        try
        {
            if (item == null) return "";
            var type = item.GetType();
            var parts = new List<string>();
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (field.FieldType != typeof(string)) continue;
                var value = field.GetValue(item) as string;
                if (!string.IsNullOrEmpty(value)) parts.Add(field.Name + "=" + value);
            }
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.PropertyType != typeof(string) || property.GetIndexParameters().Length != 0) continue;
                string value;
                try { value = property.GetValue(item) as string; } catch { continue; }
                if (!string.IsNullOrEmpty(value)) parts.Add(property.Name + "=" + value);
            }
            return string.Join(";", parts);
        }
        catch { return ""; }
    }

    private static string Field(object item, string name)
    {
        try
        {
            var field = item?.GetType().GetField(name, BindingFlags.Public | BindingFlags.Instance);
            return field?.GetValue(item) as string ?? "";
        }
        catch { return ""; }
    }

    private static Exception Finalizer(Exception __exception)
    {
        if (__exception == null) return null;
        if (modSwallows++ < 5) GameApi.Log("npc info shim: swallowed " + __exception.GetType().Name + ": " + __exception.Message);
        return null;
    }

    private static int modSwallows;

    private static void After(object __instance)
    {
        if (__instance == null) return;
        try { GameApi.ApplyEvilLuck(); } catch { }
        if (drawRow) { try { EnsureRow(__instance); } catch (Exception e) { if (reports++ < 5) GameApi.Log("npc info row failed: " + e.GetType().Name + ": " + e.Message); } }
        pendingInstance = __instance;
        // The Mod defers button creation one frame (TimerMgr.Frame), so checking now would miss
        // it. Re-check a few frames later and only touch nodes the Mod created.
        if (!scheduled)
        {
            scheduled = true;
            try
            {
                var timer = g.timer;
                timer.Frame(new System.Action(Delayed), 3, false);
                GameApi.Log("npc info buttons: delayed check scheduled");
            }
            catch (Exception e) { scheduled = false; GameApi.Log("npc info buttons: schedule failed: " + e.Message); }
        }
    }

    private static object Prop(object instance, string name)
    {
        try { return instance?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance); }
        catch { return null; }
    }

    private static object CallStatic(string typeName, string method, params object[] arguments)
    {
        try
        {
            var type = AccessTools.TypeByName(typeName);
            var info = type?.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            return info?.Invoke(null, arguments);
        }
        catch { return null; }
    }

    // Clone a real text row and fill it with the Mod's own numbers.
    private static void EnsureRow(object instance)
    {
        var rowText = BuildLine(instance);
        if (string.IsNullOrEmpty(rowText)) return;

        var host = Prop(instance, "textStand1") as UnityEngine.UI.Text;
        var group = Prop(instance, "goGroupRoot") as GameObject;
        if (host == null || group == null) return;

        var clone = row as GameObject;
        if (clone == null || !clone)
        {
            var parent = host.transform.parent != null ? host.transform.parent : group.transform;
            clone = UnityEngine.Object.Instantiate(host.gameObject, parent, false);
            clone.name = "GGBH_EvilFall";
            clone.SetActive(true);
            try
            {
                var source = host.GetComponent<RectTransform>();
                var target = clone.GetComponent<RectTransform>();
                if (source != null && target != null)
                    target.anchoredPosition = source.anchoredPosition + new Vector2(0f, -34f);
            }
            catch { }
            row = clone;
            GameApi.Log("npc info row created: " + clone.name);
        }

        var text = clone.GetComponent<UnityEngine.UI.Text>();
        if (text == null) return;
        if (text.text == rowText && NpcInfoProbe.rowText == rowText) return;
        text.text = rowText;
        NpcInfoProbe.rowText = rowText;
        if (reports++ < 10) GameApi.Log("npc info row text: " + rowText.Replace("\n", " | "));
    }

    private static void Delayed()
    {
        scheduled = false;
        try { ActivateButtons(pendingInstance); }
        catch (Exception e) { GameApi.Log("npc info buttons: delayed failed: " + e.Message); }
    }

    private static string BuildLine(object instance)
    {
        var npcInfo = Prop(instance, "nPCInfo");
        var unit = npcInfo == null ? null : Prop(npcInfo, "unit");
        if (unit == null) return null;
        var level = CallStatic("MOD_Tc85Yz.EvilFall.EvilFall", "GetEvilFallLevelFormatter", unit, true) as string;
        var stats = CallStatic("MOD_Tc85Yz.EvilFall.EvilFall", "SexStatistics", unit) as string;
        if (string.IsNullOrEmpty(level) && string.IsNullOrEmpty(stats)) return null;
        return "堕落：" + level + (string.IsNullOrEmpty(stats) ? "" : "\n" + stats);
    }

    // The Mod instantiates goButton1 under goGrid2; one path never calls SetActive(true), so a
    // clone can stay hidden. Show them and report what exists.
    private static void ActivateButtons(object instance)
    {
        var grid = Prop(instance, "goGrid2") as GameObject;
        if (grid == null) return;
        var parent = grid.transform;
        var count = parent.childCount;
        if (dumps++ < 3)
        {
            GameApi.Log("npc info buttons: goGrid2 children=" + count);
            for (var i = 0; i < count; i++)
            {
                var child = parent.GetChild(i);
                if (child == null) continue;
                var label = child.GetComponent<UnityEngine.UI.Text>();
                GameApi.Log($"npc info buttons:   {child.name} active={child.gameObject.activeSelf} text={(label != null ? label.text : "<none>")}");
            }
        }
        // This build's grid positions its buttons by hand (no LayoutGroup), so a clone keeps the
        // template's world position and lands on top of an existing row. Lay them out ourselves.
        // RectTransform must be fetched with GetComponent: the interop Transform from GetChild is
        // not castable to RectTransform, and an "as" cast silently yields null.
        var slots = new List<RectTransform>();
        var extra = new List<Transform>();
        for (var i = 0; i < count; i++)
        {
            var child = parent.GetChild(i);
            if (child == null) continue;
            if (child.name.StartsWith("npcInfo_", StringComparison.Ordinal)) slots.Add(child.GetComponent<RectTransform>());
            else extra.Add(child);
        }
        slots.RemoveAll(r => r == null);
        if (extra.Count == 0) return;
        foreach (var child in extra)
        {
            if (child.gameObject.activeSelf) continue;
            child.gameObject.SetActive(true);
            GameApi.Log("npc info buttons: activated " + child.name);
        }

        var minX = slots.Count > 0 ? slots.Min(r => r.anchoredPosition.x) : -540f;
        var topY = slots.Count > 0 ? slots.Max(r => r.anchoredPosition.y) : 60f;
        var stepX = 120f;
        var stepY = 130f;
        if (slots.Count >= 2)
        {
            var xs = slots.Select(r => r.anchoredPosition.x).Distinct().OrderBy(v => v).ToArray();
            if (xs.Length >= 2) stepX = xs[1] - xs[0];
            var ys = slots.Select(r => r.anchoredPosition.y).Distinct().OrderByDescending(v => v).ToArray();
            if (ys.Length >= 2) stepY = ys[0] - ys[1];
        }
        var columns = Math.Max(1, slots.Count(r => Math.Abs(r.anchoredPosition.y - topY) < 1f));

        for (var k = 0; k < extra.Count; k++)
        {
            var rect = extra[k].GetComponent<RectTransform>();
            if (rect == null) { GameApi.Log("npc info buttons: no rect for " + extra[k].name); continue; }
            var index = slots.Count + k;
            var column = index % columns;
            var row = index / columns;
            rect.anchoredPosition = new Vector2(minX + column * stepX, topY - row * stepY);
            GameApi.Log($"npc info buttons: placed {extra[k].name} at ({rect.anchoredPosition.x:0},{rect.anchoredPosition.y:0})");
        }
    }
}
