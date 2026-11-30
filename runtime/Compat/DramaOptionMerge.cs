using System.Reflection;
using System.Text.Json;
using HarmonyLib;

namespace GGBH.Compat;

/// <summary>
/// Applies dialogue-option patches that the Mod misses because of a file-name mismatch.
///
/// MOD_Tc85Yz.DramaOptionsTool.Init reads ModAssets/剧情选项.json from every project, but the
/// packaged mods ship the merged file as ModAssets/剧情选项合并.json. The content is valid:
/// [{"剧情ID":22702,"选项ID":"227038|-231727515|245754874","添加位置":-1}, ...]
/// so nothing was ever merged and the extra conversation options never showed up.
///
/// Runs after the Mod's own Init and calls the same Drama.ModifyOptions it would have called.
/// </summary>
internal static class DramaOptionMerge
{
    private static readonly string[] Names = { "剧情选项合并.json", "剧情选项.json" };

    internal static void Apply()
    {
        try
        {
            var dramaType = AccessTools.TypeByName("MOD_Tc85Yz.Drama");
            // ModifyOptions has three overloads; picking by name alone throws AmbiguousMatchException.
            // The merged file's 添加位置 maps onto the (int, string, int index) overload.
            var candidates = dramaType?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .Where(m => m.Name == "ModifyOptions").ToArray();
            var modify = candidates?.FirstOrDefault(m =>
            {
                var types = m.GetParameters().Select(p => p.ParameterType).ToArray();
                return types.Length == 3 && types[0] == typeof(int) && types[1] == typeof(string) && types[2] == typeof(int);
            }) ?? candidates?.FirstOrDefault();
            if (modify == null) { GameApi.Log("drama options: Drama.ModifyOptions not found"); return; }

            var applied = 0;
            foreach (var root in ModRoots())
            {
                var assets = Path.Combine(root, "ModAssets");
                if (!Directory.Exists(assets)) continue;
                foreach (var name in Names)
                {
                    var path = Path.Combine(assets, name);
                    if (!File.Exists(path)) continue;
                    applied += ApplyFile(path, modify);
                    break;
                }
            }
            GameApi.Log("drama options: applied " + applied + " entries");
        }
        catch (Exception e) { GameApi.Log("drama options failed: " + e.GetType().Name + ": " + e.Message); }
    }

    private static int ApplyFile(string path, MethodInfo modify)
    {
        var applied = 0;
        try
        {
            var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            using var document = JsonDocument.Parse(File.ReadAllText(path), options);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return 0;
            foreach (var row in document.RootElement.EnumerateArray())
            {
                if (!TryInt(row, "剧情ID", out var dramaId)) continue;
                if (!row.TryGetProperty("选项ID", out var optionNode)) continue;
                var optionList = optionNode.GetString();
                if (string.IsNullOrEmpty(optionList)) continue;
                var index = TryInt(row, "添加位置", out var parsedIndex) ? parsedIndex : -1;
                try
                {
                    modify.Invoke(null, new object[] { dramaId, optionList, index });
                    applied++;
                }
                catch (Exception e) { GameApi.Log($"drama options: drama {dramaId} failed: {e.GetType().Name}: {e.Message}"); }
            }
            GameApi.Log($"drama options: {Path.GetFileName(path)} -> {applied} entries");
        }
        catch (Exception e) { GameApi.Log("drama options parse failed for " + Path.GetFileName(path) + ": " + e.Message); }
        return applied;
    }

    private static bool TryInt(JsonElement row, string name, out int value)
    {
        value = 0;
        if (!row.TryGetProperty(name, out var node)) return false;
        return node.ValueKind switch
        {
            JsonValueKind.Number => node.TryGetInt32(out value),
            JsonValueKind.String => int.TryParse(node.GetString(), out value),
            _ => false
        };
    }

    // Same enumeration the Mod uses: every project's own root under ModExportData.
    private static IEnumerable<string> ModRoots()
    {
        var roots = new List<string>();
        try
        {
            var modMgr = g.mod;
            var mods = modMgr?.modDatas;
            if (mods != null)
            {
                foreach (var project in mods)
                {
                    if (project == null) continue;
                    string root;
                    try { root = modMgr!.GetModPathRoot(project.soleID); } catch { continue; }
                    if (!string.IsNullOrEmpty(root) && Directory.Exists(root)) roots.Add(root);
                }
            }
        }
        catch (Exception e) { GameApi.Log("drama options: mod roots failed: " + e.Message); }
        return roots;
    }
}
