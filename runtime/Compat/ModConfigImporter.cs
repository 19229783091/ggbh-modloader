namespace GGBH.Compat;

/// <summary>主动导入已激活 Mod 的 ModExcel；项目元数据决定文件是否需要解密。</summary>
internal static class ModConfigImporter
{
    internal static void Run()
    {
        try
        {
            var root = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
            if (string.IsNullOrEmpty(root)) return;
            if (Path.GetFileName(root.TrimEnd('/')) != "ModExportData") root = Path.Combine(root, "ModExportData");
            var manager = g.mod;
            foreach (var dir in Directory.GetDirectories(root, "MB_*").OrderBy(p => p, StringComparer.Ordinal))
            {
                var excel = Path.Combine(dir, "ModExcel");
                if (!Directory.Exists(excel)) continue;
                ModExportData.Data? data = null;
                var cache = Path.Combine(dir, "ModExportData.cache");
                try
                {
                    if (File.Exists(cache)) data = ModImportTool.LoadModExportData(cache);
                    GameApi.Log($"mod config cache: {Path.GetFileName(dir)} data={data != null} project={data?.projectData != null}");
                }
                catch (Exception e) { GameApi.Log("mod config cache failed: " + e.Message); }
                // LoadMod on mobile may return an empty pair. The already loaded project
                // metadata contains excelEncrypt; an empty Data without it silently exits.
                if (data?.projectData == null)
                {
                    string? ns = null;
                    for (var i = 0; i < manager.allModPaths.Count; i++)
                        if (manager.allModPaths[i].t2.TrimEnd('/') == dir.TrimEnd('/')) ns = manager.allModPaths[i].t1;
                    ModProject.ProjectData? project = null;
                    for (var i = 0; i < manager.modDatas.Count; i++)
                    {
                        var p = manager.modDatas[i];
                        if (p.soleID == ns) { project = p; break; }
                    }
                    if (project == null) { GameApi.Log("mod config import: missing project " + ns); continue; }
                    data = new ModExportData.Data { projectData = project, modNamespace = ns,
                        items = new Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Collections.Generic.List<Il2CppSystem.Collections.Generic.Dictionary<string, string>>>() };
                }
                GameApi.Log($"mod config import project: {data.projectData.soleID} encrypted={data.projectData.excelEncrypt} tables={data.items?.Count}");
                foreach (var file in Directory.GetFiles(excel, "*.json", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
                {
                    try
                    {
                        ModImportTool.ImportJson(data, file);
                        GameApi.Log("mod config import returned: " + Path.GetFileName(file));
                    }
                    catch (Exception e) { GameApi.Log("mod config import failed " + Path.GetFileName(file) + ": " + e); }
                }
            }
        }
        catch (Exception e) { GameApi.Log("mod config import failed: " + e); }
    }
}
