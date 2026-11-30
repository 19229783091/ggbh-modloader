using System.Text.Json;
using GGBH.BundlePrep;

if (args.Length == 0) return Usage();

switch (args[0])
{
    case "self-test":
        return SelfTest();
    case "dump" when args.Length == 3:
    {
        var bc3 = args[1] == "bc3";
        var block = Convert.FromHexString(args[2]);
        var rgba = BundleConversion.DecodeBc(block, 4, 4, 1, bc3);
        Console.WriteLine(Convert.ToHexString(rgba).ToLowerInvariant());
        return 0;
    }
    case "oracle" when args.Length == 2:
    {
        var index = 0;
        foreach (var line in File.ReadLines(args[1]))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) continue;
            var rgba = BundleConversion.DecodeBc(Convert.FromHexString(parts[1]), 4, 4, 1, parts[0] == "bc3");
            Console.WriteLine($"{index++} {Convert.ToHexString(rgba).ToLowerInvariant()}");
        }
        return 0;
    }
    case "convert" when args.Length == 3:
    {
        var report = BundleConversion.Convert(args[1], args[2]);
        Console.WriteLine(JsonSerializer.Serialize(report));
        return 0;
    }
    case "prepare" when args.Length is 3 or 4:
    {
        var index = BundlePreparer.Prepare(args[1], args[2], args.Length == 4
            ? (path, state) => Console.Error.WriteLine($"{state}\t{path}")
            : null);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            index.ModID,
            Files = index.Files.Count,
            Textures = index.Files.Sum(f => f.Report.TexturesDecoded),
            DecodedBytes = index.Files.Sum(f => f.Report.DecodedBytes)
        }));
        return 0;
    }
    default:
        return Usage();
}

static int Usage()
{
    Console.Error.WriteLine("""
        Usage:
          BundlePrepare self-test
          BundlePrepare dump bc1|bc3 <block-hex>     # 4x4 block -> 64-byte RGBA hex
          BundlePrepare convert <source.ab> <dest.ab>
          BundlePrepare prepare <MB_id modRoot> <cacheRoot>
        """);
    return 2;
}

static int SelfTest()
{
    var failures = 0;
    void Check(string name, bool ok, string detail = "")
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name + (ok ? "" : " " + detail));
        if (!ok) failures++;
    }

    // BC1: color0 pure red (0xF800), color1 blue (0x001F), all indices 0 -> red.
    var bc1 = Convert.FromHexString("00f81f0000000000");
    var rgba1 = BundleConversion.DecodeBc(bc1, 4, 4, 1, false);
    Check("bc1 length", rgba1.Length == 64, rgba1.Length.ToString());
    Check("bc1 red", rgba1[0] == 255 && rgba1[1] == 0 && rgba1[2] == 0 && rgba1[3] == 255,
        Convert.ToHexString(rgba1.AsSpan(0, 4)));

    // BC1 three-color mode: color0 <= color1, index 3 = transparent black.
    var bc1a = Convert.FromHexString("1f0000f8ffffffff");
    var rgba1a = BundleConversion.DecodeBc(bc1a, 4, 4, 1, false);
    Check("bc1 transparent", rgba1a[3] == 0, Convert.ToHexString(rgba1a.AsSpan(0, 4)));

    // BC3: alpha0=255, alpha1=0, all alpha indices 0 -> 255; color block red.
    var bc3 = Convert.FromHexString("ff00" + "000000000000" + "00f81f0000000000");
    var rgba3 = BundleConversion.DecodeBc(bc3, 4, 4, 1, true);
    Check("bc3 length", rgba3.Length == 64, rgba3.Length.ToString());
    Check("bc3 red opaque", rgba3[0] == 255 && rgba3[3] == 255, Convert.ToHexString(rgba3.AsSpan(0, 4)));

    // Mip chain: 8x8 with 2 mips -> 64*4 + 16*4 bytes.
    var mip = new byte[(8 / 4) * (8 / 4) * 8 + (4 / 4) * (4 / 4) * 8];
    var rgbaMip = BundleConversion.DecodeBc(mip, 8, 8, 2, false);
    Check("mip decoded size", rgbaMip.Length == 8 * 8 * 4 + 4 * 4 * 4, rgbaMip.Length.ToString());

    try { BundleConversion.DecodeBc(new byte[7], 4, 4, 1, false); Check("reject truncated", false); }
    catch (InvalidDataException) { Check("reject truncated", true); }

    Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
    return failures == 0 ? 0 : 1;
}
