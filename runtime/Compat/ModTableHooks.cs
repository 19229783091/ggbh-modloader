using System.Globalization;
using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppNewtonsoft.Json.Linq;

namespace GGBH.Compat;

/// <summary>在原 ImportJson 作用域捕获解密后的 JArray，按 Android 配置字段补行。</summary>
internal static class ModTableHooks
{
    private sealed class ImportScope { internal string Path = ""; internal JArray? Json; }
    [ThreadStatic] private static Stack<ImportScope>? scopes;
    private static int itemCalls;

    internal static void Install()
    {
        try
        {
            var harmony = new Harmony("GGBH.Bridge.ModTable");
            var import = AccessTools.Method(typeof(ModImportTool), "ImportJson", new[] { typeof(ModExportData.Data), typeof(string) });
            harmony.Patch(import, prefix: new HarmonyMethod(typeof(ModTableHooks), nameof(ImportPrefix)),
                postfix: new HarmonyMethod(typeof(ModTableHooks), nameof(ImportPostfix)),
                finalizer: new HarmonyMethod(typeof(ModTableHooks), nameof(ImportFinalizer)));
            var captures = 0;
            foreach (var method in typeof(JArray).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == "Load" && m.ReturnType == typeof(JArray)))
            {
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(ModTableHooks), nameof(JsonLoaded)));
                captures++;
            }
            var item = AccessTools.Method(typeof(ModImportTool), "LoadTableItem");
            harmony.Patch(item, prefix: new HarmonyMethod(typeof(ModTableHooks), nameof(ItemPrefix)));
            GameApi.Log($"mod table hooks installed; ImportJson=True; JArray.Load={captures}; typed row apply=v1");
        }
        catch (Exception e) { GameApi.Log("mod table hooks failed: " + e); }
    }

    private static void ImportPrefix(ModExportData.Data __0, string __1)
    {
        (scopes ??= new()).Push(new ImportScope { Path = __1 });
        GameApi.Log($"ModImportTool.ImportJson enter: {__1}; data={__0 != null}; project={__0?.projectData != null}");
    }

    private static void JsonLoaded(JArray __result)
    {
        if (scopes?.Count > 0 && __result != null) scopes.Peek().Json = __result;
    }

    private static void ImportPostfix(ModExportData.Data __0, string __1)
    {
        try
        {
            var captured = scopes?.Count > 0 ? scopes.Peek().Json : null;
            if (captured == null) { GameApi.Log("ModImportTool.ImportJson returned without captured JArray: " + __1); return; }
            var table = Path.GetFileNameWithoutExtension(__1);
            using var document = JsonDocument.Parse(captured.ToString());
            var applied = 0;
            var failed = 0;
            foreach (var row in document.RootElement.EnumerateArray())
            {
                try { ApplyTableRow(table, row); applied++; }
                catch (Exception e) { failed++; GameApi.Log("mod table row failed: " + table + ": " + e); }
            }
            if (table == "RoleDress" && applied > 0) RefreshDressIndex(document.RootElement);
            DumpTable(table, __1, captured);
            GameApi.Log($"ModImportTool apply rows: {table} x{applied}; failed={failed}");
        }
        catch (Exception e) { GameApi.Log("ModImportTool apply failed for " + __1 + ": " + e); }
    }

    // Writes the decrypted table next to the loader so the on-disk content can be compared with
    // what the Mod's other tables reference. Enabled by ModBridge/table-dump.on.
    private static void DumpTable(string table, string path, JArray captured)
    {
        try
        {
            var root = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
            if (string.IsNullOrEmpty(root)) return;
            var marker = Path.Combine(root, "ModBridge", "table-dump.on");
            if (!File.Exists(marker)) return;
            var all = File.Exists(Path.Combine(root, "ModBridge", "table-dump-all.on"));
            if (!all && table != "RoleCreateFeature" && table != "ModNpcAddWorld" && table != "LocalText") return;
            var modName = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path)) ?? "");
            var dir = Path.Combine(root, "ModBridge", "dump");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, (string.IsNullOrEmpty(modName) ? "unknown" : modName) + "-" + table + ".json");
            File.WriteAllText(file, captured.ToString());
            GameApi.Log("table dumped: " + file);
        }
        catch (Exception e) { GameApi.Log("table dump failed: " + e.Message); }
    }

    private static void ImportFinalizer()
    {
        if (scopes?.Count > 0) scopes.Pop();
    }

    private static void ItemPrefix(string __0, Il2CppSystem.Collections.Generic.Dictionary<string, string> __1)
    {
        if (itemCalls++ < 30) GameApi.Log($"ModImportTool.LoadTableItem: {__0} fields={__1?.Count}");
    }

    private static void ApplyTableRow(string table, JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object) throw new FormatException("Expected object row");
        var conf = ModTool.GetConfBase(table) ?? throw new InvalidOperationException("Missing table " + table);
        var type = typeof(ConfBaseItem).Assembly.GetType("Conf" + table + "Item", true)!;
        var id = int.Parse(Text(row.GetProperty("id")), CultureInfo.InvariantCulture);
        var exists = conf.allConfDic.TryGetValue(id, out var previous);
        if (exists && previous != null)
        {
            var fromMod = false;
            try { fromMod = previous.isModExtend; } catch { }
            if (fromMod)
            {
                // Several Mods ship the same table; letting the last one overwrite silently makes
                // an earlier Mod read someone else's row. First Mod wins.
                GameApi.Log($"mod table row kept: {table} id={id} (already provided by an earlier Mod)");
                return;
            }
        }
        // Interop returns base wrappers: rewrap the same native object with the actual row type.
        var item = exists && previous != null
            ? Activator.CreateInstance(type, new object[] { previous.Pointer })!
            : Activator.CreateInstance(type)!;
        if (!exists) InitializeGenericDefaults(type, item, table, id);
        var supplied = 0;
        var ignored = new List<string>();
        foreach (var field in row.EnumerateObject())
        {
            var property = type.GetProperty(field.Name, BindingFlags.Public | BindingFlags.Instance);
            if (property?.CanWrite != true) { ignored.Add(field.Name); continue; }
            property.SetValue(item, ConvertValue(field.Value, property.PropertyType));
            supplied++;
        }
        // Decide from the source JSON: interop array length is not exposed as a normal property,
        // so a reflection check silently reported "unknown" and the row was still stored.
        if (table == "ModNpcAddWorld")
        {
            // bornLuck/addLuck are Il2CppStructArray<int>, not strings. Ids the Mod never shipped
            // and this build does not have are generated by the compat layer instead of dropped.
            foreach (var fieldName in new[] { "bornLuck", "addLuck" })
            {
                var property = type.GetProperty(fieldName, BindingFlags.Public | BindingFlags.Instance);
                if (property == null || property.CanWrite != true) continue;
                if (property.GetValue(item) is not Il2CppStructArray<int> raw || raw.Length == 0) continue;
                var kept = new List<int>();
                var generated = new List<int>();
                var dropped = new List<int>();
                for (var index = 0; index < raw.Length; index++)
                {
                    var luckId = raw[index];
                    if (luckId == 0) continue;
                    if (g.conf.roleCreateFeature.allConfDic.ContainsKey(luckId)) { kept.Add(luckId); continue; }
                    if (EvilLuckFix.EnsureLuck(luckId)) { kept.Add(luckId); generated.Add(luckId); }
                    else dropped.Add(luckId);
                }
                property.SetValue(item, new Il2CppStructArray<int>(kept.ToArray()));
                GameApi.Log($"ModNpcAddWorld {fieldName}: kept={kept.Count} generated=[{string.Join(",", generated)}] dropped=[{string.Join(",", dropped)}]");
            }
        }
        var baseItem = new ConfBaseItem(((Il2CppObjectBase)item).Pointer) { isModExtend = true };
        if (!exists) conf.AddItem(baseItem);
        var stored = conf.allConfDic.TryGetValue(id, out var check) && check != null;
        GameApi.Log($"mod table row applied: {table} id={id} existing={exists} fields={supplied} ignored=[{string.Join(",", ignored)}] stored={stored}");
        if (!stored) throw new InvalidOperationException("AddItem did not retain row " + id);
    }

    // Members surface as properties in Il2CppInterop, not fields, so both have to be checked.
    private static int Length(object item, string memberName)
    {
        try
        {
            var type = item.GetType();
            object value = null;
            var property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.Instance);
            if (property != null) value = property.GetValue(item);
            else
            {
                var field = type.GetField(memberName, BindingFlags.Public | BindingFlags.Instance);
                if (field != null) value = field.GetValue(item);
            }
            if (value == null) return -1;
            var valueType = value.GetType();
            foreach (var name in new[] { "Length", "Count", "LongLength" })
            {
                var info = valueType.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                var result = info?.GetValue(value);
                if (result is int number) return number;
            }
            return -1;
        }
        catch { return -1; }
    }

    // Rows that reached the table through the game's own importer can carry null strings, and the
    // game dereferences them later (ConfRoleCreateFeatureEx.duration throws inside InitNpc). Fill
    // them once after every import so nothing downstream sees null.
    internal static void NormalizeLuckRows()
    {
        try
        {
            var table = g.conf.roleCreateFeature;
            if (table == null) return;
            var fixedRows = 0;
            foreach (var pair in table.allConfDic)
            {
                var item = table.GetItem(pair.Key);
                if (item == null) continue;
                var changed = false;
                try { if (item.duration == null) { item.duration = "0"; changed = true; } } catch { }
                try { if (item.name == null) { item.name = ""; changed = true; } } catch { }
                try { if (item.effect == null) { item.effect = ""; changed = true; } } catch { }
                try { if (item.tips == null) { item.tips = ""; changed = true; } } catch { }
                try { if (item.iconAndDesc == null) { item.iconAndDesc = ""; changed = true; } } catch { }
                try { if (item.introduceText == null) { item.introduceText = ""; changed = true; } } catch { }
                if (changed) fixedRows++;
            }
            GameApi.Log("luck rows normalized: " + fixedRows);
        }
        catch (Exception e) { GameApi.Log("luck normalize failed: " + e.GetType().Name + ": " + e.Message); }
    }

    private static void InitializeGenericDefaults(Type type, object item, string table, int id)
    {
        var defaults = new List<string>();
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length != 0) continue;
            var target = property.PropertyType;
            if (target == typeof(string))
            {
                if (property.GetValue(item) == null) { property.SetValue(item, "0"); defaults.Add(property.Name + "=0"); }
            }
            else if (target == typeof(Il2CppStringArray))
            {
                if (property.GetValue(item) == null) { property.SetValue(item, new Il2CppStringArray(Array.Empty<string>())); defaults.Add(property.Name + "=[]"); }
            }
            else if (target.IsGenericType && (target.GetGenericTypeDefinition() == typeof(Il2CppStructArray<>) || target.GetGenericTypeDefinition() == typeof(Il2CppReferenceArray<>)))
            {
                if (property.GetValue(item) == null)
                {
                    var empty = Array.CreateInstance(target.GenericTypeArguments[0], 0);
                    property.SetValue(item, Activator.CreateInstance(target, new object[] { empty }));
                    defaults.Add(property.Name + "=[]");
                }
            }
        }
        GameApi.Log($"mod table generic defaults: {table} id={id}; {string.Join(",", defaults)}");
    }

    private static void RefreshDressIndex(JsonElement rows)
    {
        var conf = new ConfRoleDress(ModTool.GetConfBase("RoleDress").Pointer);
        // ConfRoleDress.OnInit builds sex/type caches before our engine-pump import.
        // AddItem updates allConfDic/_allConfList only, so cached GetDressItem misses new rows.
        // Clear just the derived caches; GetDressItem then scans the complete typed list.
        conf.allDressManItem.Clear();
        conf.allDressWomanItem.Clear();
        foreach (var row in rows.EnumerateArray())
        {
            var id = int.Parse(Text(row.GetProperty("id")), CultureInfo.InvariantCulture);
            var item = conf.GetItem(id);
            foreach (var sex in item.sex == 0 ? new[] { 1, 2 } : new[] { item.sex })
            {
                var list = conf.GetDressItem(sex, item.type);
                var found = false;
                for (var i = 0; i < list.Count; i++) if (list[i].id == id) found = true;
                GameApi.Log($"RoleDress visible index: id={id} dressID={item.dressID} sex={sex} type={item.type} className={item.className} active={item.active} list={list.Count} present={found}");
                if (!found) throw new InvalidOperationException("RoleDress missing from GetDressItem " + id);
            }
        }
    }

    private static string Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();

    private static object? ConvertValue(JsonElement value, Type target)
    {
        var text = Text(value);
        if (target == typeof(string)) return text;
        if (target == typeof(bool)) return text == "1" || bool.TryParse(text, out var flag) && flag;
        if (target.IsEnum) return Enum.Parse(target, text);
        if (target.IsPrimitive || target == typeof(decimal)) return Convert.ChangeType(string.IsNullOrEmpty(text) ? "0" : text, target, CultureInfo.InvariantCulture);
        // string[][] rows such as NpcInitFeature.condition are indexed [i][1] / [i][2] by the
        // game (verified in PropertyCondition: it throws when an inner row has fewer than 3
        // cells). The Mod writes a single token like "gender_0_1", so expand it on '_'.
        if (target.IsGenericType && target.GetGenericTypeDefinition() == typeof(Il2CppReferenceArray<>)
            && target.GenericTypeArguments[0] == typeof(Il2CppStringArray))
        {
            var rows = Elements(value).ToArray();
            var outer = Array.CreateInstance(typeof(Il2CppStringArray), rows.Length);
            for (var i = 0; i < rows.Length; i++)
            {
                var cells = Elements(rows[i]).Select(Text).ToArray();
                if (cells.Length == 1 && cells[0].Contains('_'))
                {
                    var expanded = cells[0].Split('_');
                    if (expanded.Length >= 3) cells = expanded;
                }
                outer.SetValue(new Il2CppStringArray(cells), i);
            }
            return Activator.CreateInstance(target, new object[] { outer });
        }
        if (target.IsGenericType && (target.GetGenericTypeDefinition() == typeof(Il2CppStructArray<>) || target.GetGenericTypeDefinition() == typeof(Il2CppReferenceArray<>)))
        {
            var element = target.GenericTypeArguments[0];
            var values = Elements(value).ToArray();
            var array = Array.CreateInstance(element, values.Length);
            for (var i = 0; i < values.Length; i++) array.SetValue(ConvertValue(values[i], element), i);
            return Activator.CreateInstance(target, new object[] { array });
        }
        if (target == typeof(Il2CppStringArray)) return new Il2CppStringArray(Elements(value).Select(Text).ToArray());
        throw new NotSupportedException("Field type " + target.FullName);
    }

    private static IEnumerable<JsonElement> Elements(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray().Select(v => v.Clone()).ToArray();
        var text = Text(value);
        if (string.IsNullOrWhiteSpace(text) || text.Trim() == "0") return Array.Empty<JsonElement>();
        if (text.StartsWith("[")) { using var doc = JsonDocument.Parse(text); return doc.RootElement.EnumerateArray().Select(v => v.Clone()).ToArray(); }
        return text.Split('|').Select(s => JsonSerializer.SerializeToElement(s)).ToArray();
    }
}
