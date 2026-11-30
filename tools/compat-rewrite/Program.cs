using Mono.Cecil;
using System.Security.Cryptography;
using System.Text.Json;
using GGBH.Compat;

// Match the host's shared load context without copying PC/game proxies into the CLI output.
System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    var roots = args.Skip(3).Where(Directory.Exists).Select(Path.GetFullPath)
        .Concat(args.Length > 1 ? new[] { Path.GetDirectoryName(Path.GetFullPath(args[1]))! } : Array.Empty<string>());
    foreach (var root in roots)
    {
        var candidate = Path.Combine(root, name.Name + ".dll");
        if (File.Exists(candidate)) return context.LoadFromAssemblyPath(candidate);
    }
    return null;
};

// CLI 现在是薄壳：核心重写与 runtime 走同一个公共入口 CompatRewriter.Rewrite，
// 额外只做只读的成员缺口校验，避免出现「CLI 通过、runtime 失败」的两套逻辑。

if (args.Length >= 3 && args[0] == "--self-test") return Fixtures.Run(args[1], args[2]);
if (args.Length < 4)
{
    Console.Error.WriteLine("Usage: CompatRewrite INPUT.dll BridgeCompat.dll OUT.dll interopDir [dependency-dir ...]");
    Console.Error.WriteLine("       CompatRewrite --self-test BridgeCompat.dll OUTDIR");
    return 2;
}

var input = Path.GetFullPath(args[0]);
var helperPath = Path.GetFullPath(args[1]);
var output = Path.GetFullPath(args[2]);
var interopDir = Path.GetFullPath(args[3]);
if (input == output || helperPath == output) throw new ArgumentException("Derived output must be separate from inputs");

string Hash(string p) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant();
var inputHashBefore = Hash(input);

// === 核心：与 runtime 完全相同的公共入口 ===
var result = CompatRewriter.Rewrite(input, output, interopDir, input, args.Skip(3).Select(Path.GetFullPath));
if (Hash(input) != inputHashBefore) throw new InvalidOperationException("Input changed during rewrite");

// === CLI 附加的只读校验 ===
var dirs = args.Skip(3)
    .Select(Path.GetFullPath)
    .Append(Path.GetDirectoryName(input)!)
    .Append(Path.GetDirectoryName(helperPath)!)      // BridgeCompat.dll 所在目录（解析 GGBH.Compat.* 引用）
    .Where(Directory.Exists)
    .Distinct()
    .ToArray();
var resolver = new DefaultAssemblyResolver();
foreach (var d in dirs) resolver.AddSearchDirectory(d);
var rp = new ReaderParameters { AssemblyResolver = resolver, InMemory = true, ReadSymbols = false };
var dependencies = Metadata.Load(dirs, rp);
using var derived = AssemblyDefinition.ReadAssembly(output, rp);
var checks = Metadata.Check(derived.MainModule, dependencies);
using var helperAsm = AssemblyDefinition.ReadAssembly(helperPath, rp);
var helperChecks = Metadata.Check(helperAsm.MainModule, dependencies);
var reread = Metadata.ValidateBodies(derived.MainModule);
var gapCount = checks.Count(c => c.Status != "MATCH");
var helperGapCount = helperChecks.Count(c => c.Status != "MATCH");

var manifestPath = Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + ".manifest.json");
var manifest = new
{
    Schema = "ggbh.bridgecompat.offline.v2",
    Entry = "GGBH.Compat.CompatRewriter.Rewrite (same as runtime)",
    RuleVersion = "2026-11-15.2",
    result.Input,
    result.Output,
    result.InputSha256,
    result.OriginalMvid,
    result.DerivedMvid,
    InputUnchanged = result.InputSha256 == inputHashBefore,
    result.LegacyMapped,
    result.ChangedCallsites,
    result.AppliedOriginalRules,
    result.StructuralErrors,
    OutputSha256 = Hash(output),
    Helper = new { Path = helperPath, Sha256 = Hash(helperPath), Identity = helperAsm.Name.FullName, Mvid = helperAsm.MainModule.Mvid },
    Dependencies = dependencies.Values.Select(a => new { Identity = a.Name.FullName, Mvid = a.MainModule.Mvid }).ToArray(),
    MemberChecks = checks,
    MemberGapCount = gapCount,
    HelperMemberChecks = helperChecks,
    HelperMemberGapCount = helperGapCount,
    ExecutedTarget = false,
    Limit = "Cecil metadata verification only; native icall/runtime/Harmony/device behavior remains to be tested"
};
File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
foreach (var a in dependencies.Values) a.Dispose();

Console.WriteLine(JsonSerializer.Serialize(new
{
    Output = output,
    Manifest = manifestPath,
    result.ChangedCallsites,
    result.LegacyMapped,
    MemberGapCount = gapCount,
    HelperMemberGapCount = helperGapCount,
    InputUnchanged = result.InputSha256 == inputHashBefore,
    StructuralErrors = reread.Length
}));
return 0;
