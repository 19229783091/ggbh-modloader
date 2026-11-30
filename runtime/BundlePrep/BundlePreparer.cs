using System.Text.Json;
using System.Text.Json.Serialization;

namespace GGBH.BundlePrep;

public sealed class BundleRecord
{
    public string Relative { get; set; } = "";
    public string CacheFile { get; set; } = "";
    public long SourceLength { get; set; }
    public long OutputLength { get; set; }
    public BundleConversion.Report Report { get; set; } = new();
}

public sealed class BundleIndex
{
    public int Version { get; set; } = 1;
    public string ModID { get; set; } = "";
    public List<BundleRecord> Files { get; set; } = new();
}

/// <summary>
/// 导入期准备：把 Mod 里的 PC bundle 全部转换到 prepared-bundles/v1/&lt;modId&gt;/files，
/// 并写 ready.json。运行时只读缓存，不再做转换（与原版一致）。
/// </summary>
public static class BundlePreparer
{
    private static readonly string[] Extensions = { ".ab", ".bundle", ".unity3d" };

    public static BundleIndex Prepare(string modRoot, string cacheRoot, Action<string, string>? progress = null)
    {
        modRoot = Path.GetFullPath(modRoot).TrimEnd(Path.DirectorySeparatorChar);
        var folder = Path.GetFileName(modRoot);
        if (!folder.StartsWith("MB_", StringComparison.Ordinal) || folder.Length != 67)
            throw new InvalidDataException("Not an activated Mod directory (expect MB_<64 hex>): " + modRoot);
        var id = folder[3..];
        if (id.Any(c => !Uri.IsHexDigit(c) || char.IsUpper(c)))
            throw new InvalidDataException("Invalid Mod id: " + id);

        var root = Path.Combine(Path.GetFullPath(cacheRoot), "v1", id);
        var files = Path.Combine(root, "files");
        Directory.CreateDirectory(files);

        var index = new BundleIndex { ModID = id };
        var sources = Directory.EnumerateFiles(modRoot, "*", SearchOption.AllDirectories)
            .Where(p => Extensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)
                || Path.GetFileName(p) == "AssetBundle"
                    && Path.GetDirectoryName(p) == Path.Combine(modRoot, "ModRes", "AssetBundle"))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

        foreach (var source in sources)
        {
            var relative = Path.GetRelativePath(modRoot, source).Replace('\\', '/');
            progress?.Invoke(relative, "converting");
            var cacheFile = NameFor(relative, new FileInfo(source).Length);
            var destination = Path.Combine(files, cacheFile);
            BundleConversion.Report report;
            try
            {
                report = BundleConversion.Convert(source, destination);
            }
            catch (Exception e) when (e is NotSupportedException or InvalidDataException or EndOfStreamException)
            {
                // 转换器不认识的资产（老格式纹理、非 2020.3、缺 TypeTree 的包）不该拖垮整个导入：
                // 原样拷贝一份给运行时，记下原因。游戏侧本来就是按自己版本加载 AB 的。
                File.Copy(source, destination, true);
                report = new BundleConversion.Report
                {
                    Copied = true,
                    Warnings = { "转换失败，已原样拷贝：" + e.Message }
                };
            }
            index.Files.Add(new BundleRecord
            {
                Relative = relative,
                CacheFile = cacheFile,
                SourceLength = new FileInfo(source).Length,
                OutputLength = new FileInfo(destination).Length,
                Report = report
            });
        }

        var json = JsonSerializer.Serialize(index, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never
        });
        var ready = Path.Combine(root, "ready.json");
        var temp = ready + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, ready, true);
        progress?.Invoke(ready, "ready");
        return index;
    }

    /// <summary>不依赖加密库的可重复命名（Android Mono 上 System.Security.Cryptography 不可用）。</summary>
    private static string NameFor(string relative, long length)
    {
        ulong hash = 14695981039346656037UL;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(relative))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }
        hash ^= (ulong)length;
        hash *= 1099511628211UL;
        return hash.ToString("x16") + ".ab";
    }
}
