using System.Text.Json;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace GGBH.BundlePrep;

/// <summary>
/// 把 PC（Win64/Windows）导出的 AssetBundle 转成 Android 可加载的 bundle。
/// 语义对齐原版：校验 TypeTree / Unity 2020.3 / 平台，纹理 DXT1/DXT5 解码为 RGBA32，
/// 最后把 serialized file 的 TargetPlatform 改成 13。
/// </summary>
public static class BundleConversion
{
    public const int Version = 1;
    private const uint PlatformWindows64 = 19;
    private const uint PlatformWindows = 5;
    private const uint PlatformAndroid = 13;
    private const int TextureFormatRgb24 = 3;
    private const int TextureFormatRgba32 = 4;
    private const int TextureFormatDxt1 = 10;
    private const int TextureFormatDxt5 = 12;

    public sealed class Report
    {
        public int Version { get; set; } = BundleConversion.Version;
        public int AssetsFiles { get; set; }
        public int TexturesDecoded { get; set; }
        public long DecodedBytes { get; set; }
        public List<string> Shaders { get; set; } = new();
        public List<string> Videos { get; set; } = new();
        public List<string> Resources { get; set; } = new();
        /// <summary>原样拷贝（未重写）时为 true。</summary>
        public bool Copied { get; set; }
        /// <summary>可恢复的问题：这些资产保持原样，不阻断导入。</summary>
        public List<string> Warnings { get; set; } = new();
    }

    public static Report Convert(string source, string destination)
    {
        var manager = new AssetsManager();
        var report = new Report();
        var unpacked = destination + ".unpacked";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
            var bundle = manager.LoadBundleFile(source, false);
            if (bundle.file.DataIsCompressed)
            {
                if (bundle.file.GetCompressionType() == AssetBundleCompressionType.LZ4)
                {
                    bundle.file.DataReader = new AssetsFileReader(
                        new LZ4BlockStream(((BinaryReader)bundle.file.Reader).BaseStream,
                            bundle.file.Header.GetFileDataOffset(), bundle.file.BlockAndDirInfo.BlockInfos, 4));
                    bundle.file.DataIsCompressed = false;
                }
                else
                {
                    bundle.file = BundleHelper.UnpackBundleToStream(bundle.file,
                        new FileStream(unpacked, FileMode.Create, FileAccess.ReadWrite, FileShare.None), true);
                }
            }

            for (var i = 0; i < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; i++)
            {
                if (!bundle.file.IsAssetsFile(i)) continue;
                var instance = manager.LoadAssetsFileFromBundle(bundle, i, false);
                var file = instance.file;
                // 已经是 Android 构建、引擎同为 2020.3：bundle 本来就能被游戏直接加载，
                // 重写只会带来风险（贴图被解码、平台字段改动）。原样拷贝即可。
                if (file.Metadata.TargetPlatform == PlatformAndroid
                    && file.Metadata.UnityVersion.StartsWith("2020.3.", StringComparison.Ordinal))
                {
                    File.Copy(source, destination, true);
                    report.Copied = true;
                    report.AssetsFiles = 1;
                    return report;
                }
                if (!file.Metadata.TypeTreeEnabled)
                    throw new NotSupportedException("Bundle has no type tree: " + source);
                if (!file.Metadata.UnityVersion.StartsWith("2020.3.", StringComparison.Ordinal))
                    throw new NotSupportedException("Bundle Unity version needs verification: " + file.Metadata.UnityVersion);
                if (file.Metadata.TargetPlatform != PlatformWindows64
                    && file.Metadata.TargetPlatform != PlatformWindows
                    && file.Metadata.TargetPlatform != PlatformAndroid)
                    throw new NotSupportedException("Bundle platform needs verification: " + file.Metadata.TargetPlatform);

                report.AssetsFiles++;
                foreach (var info in file.AssetInfos)
                {
                    switch (info.GetTypeId(file))
                    {
                        case 28: // Texture2D
                        {
                            var field = manager.GetBaseField(instance, info, AssetReadFlags.None);
                            ConvertTexture(bundle.file, field, report);
                            info.SetNewData(field);
                            break;
                        }
                        case 48: // Shader
                            report.Shaders.Add(manager.GetBaseField(instance, info, AssetReadFlags.None)["m_ParsedForm"]["m_Name"].AsString);
                            break;
                        case 329: // VideoClip
                            report.Videos.Add(manager.GetBaseField(instance, info, AssetReadFlags.None)["m_Name"].AsString);
                            break;
                        case 142: // AssetBundle manifest
                        {
                            var field = manager.GetBaseField(instance, info, AssetReadFlags.None);
                            foreach (var child in field["m_Container"]["Array"].Children)
                                report.Resources.Add(child["first"].AsString);
                            break;
                        }
                    }
                }

                file.Metadata.TargetPlatform = PlatformAndroid;
                bundle.file.BlockAndDirInfo.DirectoryInfos[i].SetNewData(file);
            }

            if (report.AssetsFiles == 0)
                throw new InvalidDataException("No serialized file in bundle: " + source);

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
            using (var writer = new AssetsFileWriter(destination))
                bundle.file.Write(writer, 0);
            return report;
        }
        finally
        {
            manager.UnloadAll(false);
            if (File.Exists(unpacked)) File.Delete(unpacked);
        }
    }

    private static void ConvertTexture(AssetBundleFile bundle, AssetTypeValueField texture, Report report)
    {
        var format = texture["m_TextureFormat"].AsInt;
        if (format is TextureFormatRgb24 or TextureFormatRgba32) return;
        if (format is not (TextureFormatDxt1 or TextureFormatDxt5))
        {
            // Android 原生格式（ASTC/ETC2 等）本来就是设备侧格式，不需要、也不该在导入期解码。
            // 早期版本在这里抛 NotSupportedException，导致整个 Mod 导入失败；现在只记一条警告。
            report.Warnings.Add("纹理保持原格式(" + format + ")：" + texture["m_Name"].AsString);
            return;
        }
        if (texture["m_ImageCount"].AsInt != 1 || texture["m_TextureDimension"].AsInt != 2)
            throw new NotSupportedException("Expected a 2D texture: " + texture["m_Name"].AsString);

        var width = texture["m_Width"].AsInt;
        var height = texture["m_Height"].AsInt;
        var mips = texture["m_MipCount"].AsInt;
        var stream = texture["m_StreamData"];
        var data = texture["image data"].AsByteArray;

        if (data == null || data.Length == 0)
        {
            var name = stream["path"].AsString.Replace('\\', '/').Split('/').Last();
            var index = bundle.GetFileIndex(name);
            if (index < 0) throw new InvalidDataException("Texture resource missing: " + name);
            bundle.GetFileRange(index, out var offset, out var length);
            var relative = checked((long)stream["offset"].AsULong);
            var size = stream["size"].AsUInt;
            if (relative < 0 || size <= 0 || relative > length - size || size > int.MaxValue)
                throw new InvalidDataException("Invalid texture resource range");
            bundle.DataReader.Position = checked(offset + relative);
            data = ((BinaryReader)bundle.DataReader).ReadBytes((int)size);
            if (data.Length != size) throw new EndOfStreamException("Truncated texture resource");
        }

        var rgba = DecodeBc(data, width, height, mips, format == TextureFormatDxt5);
        texture["m_TextureFormat"].AsInt = TextureFormatRgba32;
        texture["m_CompleteImageSize"].AsInt = rgba.Length;
        texture["image data"].AsByteArray = rgba;
        stream["path"].AsString = "";
        stream["offset"].AsULong = 0;
        stream["size"].AsUInt = 0;
        texture["m_StreamingMipmaps"].AsBool = false;
        if (!texture["m_StreamingMipmapsPriority"].IsDummy)
            texture["m_StreamingMipmapsPriority"].AsInt = 0;

        report.TexturesDecoded++;
        report.DecodedBytes += rgba.Length;
    }

    public static byte[] DecodeBc(byte[] data, int width, int height, int mipCount, bool bc3)
    {
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384 || mipCount <= 0 || mipCount > 15)
            throw new InvalidDataException("Invalid texture dimensions or mip count");

        long decodedSize = 0, encodedSize = 0;
        int w = width, h = height;
        for (var i = 0; i < mipCount; i++)
        {
            decodedSize += (long)w * h * 4;
            encodedSize += (long)((w + 3) / 4) * ((h + 3) / 4) * (bc3 ? 16 : 8);
            w = Math.Max(1, w / 2);
            h = Math.Max(1, h / 2);
        }
        if (data.Length != encodedSize)
            throw new InvalidDataException("BC texture size mismatch: " + data.Length + " != " + encodedSize);

        var output = new byte[decodedSize];
        long outPos = 0;
        var pos = 0;
        w = width; h = height;
        var palette = new byte[16];
        var alpha = new byte[8];
        for (var mip = 0; mip < mipCount; mip++)
        {
            for (var y = 0; y < h; y += 4)
            for (var x = 0; x < w; x += 4)
            {
                ulong alphaBits = 0;
                if (bc3)
                {
                    alpha[0] = data[pos]; alpha[1] = data[pos + 1];
                    if (alpha[0] > alpha[1])
                        for (var i = 1; i <= 6; i++) alpha[i + 1] = (byte)(((7 - i) * alpha[0] + i * alpha[1]) / 7);
                    else
                    {
                        for (var i = 1; i <= 4; i++) alpha[i + 1] = (byte)(((5 - i) * alpha[0] + i * alpha[1]) / 5);
                        alpha[6] = 0; alpha[7] = 255;
                    }
                    for (var i = 0; i < 6; i++) alphaBits |= (ulong)data[pos + 2 + i] << (i * 8);
                    pos += 8;
                }

                var c0 = data[pos] | (data[pos + 1] << 8);
                var c1 = data[pos + 2] | (data[pos + 3] << 8);
                Color565(c0, palette, 0);
                Color565(c1, palette, 4);
                var fourColors = bc3 || c0 > c1;
                for (var i = 0; i < 3; i++)
                {
                    palette[8 + i] = (byte)(fourColors ? (2 * palette[i] + palette[4 + i]) / 3 : (palette[i] + palette[4 + i]) / 2);
                    palette[12 + i] = (byte)(fourColors ? (palette[i] + 2 * palette[4 + i]) / 3 : 0);
                }
                palette[11] = 255;
                palette[15] = (byte)(fourColors ? 255 : 0);
                var indices = (uint)(data[pos + 4] | (data[pos + 5] << 8) | (data[pos + 6] << 16) | (data[pos + 7] << 24));
                pos += 8;

                for (var py = 0; py < 4; py++)
                for (var px = 0; px < 4; px++)
                {
                    if (x + px >= w || y + py >= h) continue;
                    var bit = py * 4 + px;
                    var color = (int)(((indices >> (bit * 2)) & 3) * 4);
                    var target = (int)outPos + ((y + py) * w + x + px) * 4;
                    output[target] = palette[color];
                    output[target + 1] = palette[color + 1];
                    output[target + 2] = palette[color + 2];
                    output[target + 3] = bc3 ? alpha[(int)((alphaBits >> (bit * 3)) & 7)] : palette[color + 3];
                }
            }
            outPos += (long)w * h * 4;
            w = Math.Max(1, w / 2);
            h = Math.Max(1, h / 2);
        }
        return output;
    }

    private static void Color565(int value, byte[] colors, int offset)
    {
        var r = (value >> 11) & 0x1F;
        var g = (value >> 5) & 0x3F;
        var b = value & 0x1F;
        colors[offset] = (byte)((r << 3) | (r >> 2));
        colors[offset + 1] = (byte)((g << 2) | (g >> 4));
        colors[offset + 2] = (byte)((b << 3) | (b >> 2));
        colors[offset + 3] = 255;
    }
}

public static class BundlePreparation
{
    private sealed class Request
    {
        public string Source { get; set; } = "";
        public string Destination { get; set; } = "";
        public string Result { get; set; } = "";
    }

    /// <summary>供 JNI/hostfxr 宿主调用：json = {Source,Destination,Result}。</summary>
    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    public static int ConvertBundle(IntPtr json, int length)
    {
        Request? request = null;
        try
        {
            var buffer = new byte[length];
            System.Runtime.InteropServices.Marshal.Copy(json, buffer, 0, length);
            request = JsonSerializer.Deserialize<Request>(buffer);
            var report = BundleConversion.Convert(request!.Source, request.Destination);
            File.WriteAllText(request.Result, JsonSerializer.Serialize(new { Report = report }));
            return 0;
        }
        catch (Exception e)
        {
            try
            {
                if (request?.Result != null)
                    File.WriteAllText(request.Result, JsonSerializer.Serialize(new { Error = e.ToString() }));
            }
            catch { }
            return 1;
        }
    }
}
