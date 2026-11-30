using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;

namespace GGBH.Compat;

public sealed record CompatRewriteResult(string Input, string Output, string InputSha256, Guid OriginalMvid, Guid DerivedMvid, int LegacyMapped, int ChangedCallsites, string[] AppliedOriginalRules, string[] StructuralErrors);

public static class CompatRewriter
{
    public static CompatRewriteResult Rewrite(string input, string output, string interopDir, string? sourcePath = null, IEnumerable<string>? extraDirs = null)
    {
        input = Path.GetFullPath(input); output = Path.GetFullPath(output); interopDir = Path.GetFullPath(interopDir);
        if (input == output) throw new ArgumentException("Derived output must differ from input", nameof(output));
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var sourceHash = Hash(input);
        var helperRoot = Path.GetDirectoryName(typeof(CompatRewriter).Assembly.Location)!;
        var dirs = new[] { Path.GetDirectoryName(input)!, helperRoot, interopDir, Path.Combine(interopDir, "interop"), Path.Combine(helperRoot, "interop"), Path.Combine(helperRoot, "runtime") }
            .Concat(extraDirs ?? Enumerable.Empty<string>())
            .Where(Directory.Exists)
            .Distinct()
            .ToArray();
        var resolver = new DefaultAssemblyResolver(); foreach (var d in dirs) if (Directory.Exists(d)) resolver.AddSearchDirectory(d);
        var rp = new ReaderParameters { AssemblyResolver = resolver, InMemory = true, ReadSymbols = false };
        using var asm = AssemblyDefinition.ReadAssembly(input, rp);
        using var helper = AssemblyDefinition.ReadAssembly(typeof(CompatRewriter).Assembly.Location, rp);
        var originalMvid = asm.MainModule.Mvid;
        var runtimePath = dirs
            .SelectMany(d => new[] { Path.Combine(d, "Il2CppInterop.Runtime.dll"), Path.Combine(d, "interop", "Il2CppInterop.Runtime.dll") })
            .FirstOrDefault(File.Exists);
        using var runtime = runtimePath == null ? null : AssemblyDefinition.ReadAssembly(runtimePath, rp);
        if (runtime == null)
            throw new InvalidOperationException("Il2CppInterop.Runtime not found under interopDir=" + interopDir);
        var unmapped = new List<string>();
        var mapped = MigrateUnhollower(asm.MainModule, runtime, unmapped);
        if (unmapped.Count != 0)
            throw new InvalidDataException("Unmapped Unhollower references (" + unmapped.Count + "): " + string.Join(", ", unmapped));
        var originalRules = ApplyOriginalRules(asm.MainModule, dirs);
        originalRules.AddRange(ApplyFaturyRules(asm.MainModule));
        originalRules.AddRange(ApplyModOrderRule(asm.MainModule));
        originalRules.AddRange(ApplyKnownGameRenames(asm.MainModule, dirs));
        originalRules.AddRange(ApplyUiNullSafety(asm.MainModule));
        originalRules.AddRange(ApplyVideoShims(asm.MainModule));
        originalRules.AddRange(ApplySignatureFixes(asm.MainModule, dirs));
        originalRules.AddRange(ApplyOptionalUiElementsRule(asm.MainModule));
        originalRules.AddRange(ApplyInstructionTrace(asm.MainModule));
        bool ValidGetter(string owner, string name) => HasMethod(dirs, "Assembly-CSharp", owner, m => m.Name == name && !m.HasThis && m.Parameters.Count == 0 && m.ReturnType.FullName == "System.UInt64");
        var changes = RewriteRules.Apply(asm.MainModule, helper.MainModule, ValidGetter);
        var structural = Metadata.ValidateBodies(asm.MainModule);
        if (structural.Length != 0) throw new InvalidDataException(string.Join("\n", structural));
        asm.MainModule.Mvid = Guid.NewGuid(); asm.Write(output, new WriterParameters { WriteSymbols = false });
        using var derived = AssemblyDefinition.ReadAssembly(output, rp);
        var result = new CompatRewriteResult(input, output, sourceHash, originalMvid, derived.MainModule.Mvid, mapped, changes.Count, originalRules.ToArray(), Metadata.ValidateBodies(derived.MainModule));
        var manifest = Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + ".manifest.json");
        File.WriteAllText(manifest, JsonSerializer.Serialize(new { Schema = "ggbh.bridgecompat.runtime.v1", Result = result, SourcePath = sourcePath, Helper = typeof(CompatRewriter).Assembly.FullName, InputUnchanged = Hash(input) == sourceHash, Changes = changes }, new JsonSerializerOptions { WriteIndented = true }));
        return result;
    }

    private static string Hash(string path) => PortableSha256.OfFile(path);
    private static bool IsUnhollower(TypeReference t)
    {
        while (t is TypeSpecification s) t = s.ElementType;
        var scope = t.Scope?.Name ?? "";
        return scope is "UnhollowerBaseLib" or "UnhollowerRuntimeLib" or "UnhollowerBaseLib.dll" or "UnhollowerRuntimeLib.dll";
    }
    private static int MigrateUnhollower(ModuleDefinition module, AssemblyDefinition runtime, List<string> unmapped)
    {
        var targetScope = module.AssemblyReferences.FirstOrDefault(r => r.Name == runtime.Name.Name);
        if (targetScope == null) { targetScope = AssemblyNameReference.Parse(runtime.Name.FullName); module.AssemblyReferences.Add(targetScope); }
        var runtimeTypes = Metadata.All(runtime.MainModule.Types).ToDictionary(t => t.FullName);
        var mapped = 0;
        foreach (var tr in module.GetTypeReferences().Where(IsUnhollower).ToArray())
        {
            var old = tr.FullName; var suffix = old.StartsWith("UnhollowerBaseLib.", StringComparison.Ordinal) ? old[18..] : old.StartsWith("UnhollowerRuntimeLib.", StringComparison.Ordinal) ? old[21..] : old;
            var candidates = new[] { "Il2CppInterop.Runtime." + suffix, "Il2CppInterop.Runtime.InteropTypes." + suffix, "Il2CppInterop.Runtime.InteropTypes.Arrays." + suffix, "Il2CppInterop.Runtime.Injection." + suffix, "Il2CppInterop.Runtime.Attributes." + suffix, "Il2CppInterop.Runtime.Runtime." + suffix };
            var target = candidates.Select(n => runtimeTypes.GetValueOrDefault(n)).FirstOrDefault(t => t != null);
            if (target == null) { unmapped.Add(old); continue; }
            tr.Namespace = target.Namespace; tr.Name = target.Name; if (tr.DeclaringType == null) tr.Scope = targetScope; mapped++;
        }
        return mapped;
    }
    private static bool HasType(IEnumerable<string> dirs, string assemblyName, string fullName)
    {
        foreach (var d in dirs) { var path = Path.Combine(d, assemblyName + ".dll"); if (!File.Exists(path)) continue; try { using var a = AssemblyDefinition.ReadAssembly(path); if (Metadata.All(a.MainModule.Types).Any(t => t.FullName == fullName)) return true; } catch { } }
        return false;
    }
    private static bool HasMethod(IEnumerable<string> dirs, string assemblyName, string fullName, Func<MethodDefinition, bool> predicate)
    {
        foreach (var d in dirs) { var path = Path.Combine(d, assemblyName + ".dll"); if (!File.Exists(path)) continue; try { using var a = AssemblyDefinition.ReadAssembly(path); var t = Metadata.All(a.MainModule.Types).FirstOrDefault(x => x.FullName == fullName); if (t?.Methods.Any(predicate) == true) return true; } catch { } }
        return false;
    }
    private static string ReadIdentity(string path) { using var a = AssemblyDefinition.ReadAssembly(path); return a.Name.FullName; }
    private static AssemblyNameReference AddReference(ModuleDefinition module, string fullName) { var reference = AssemblyNameReference.Parse(fullName); module.AssemblyReferences.Add(reference); return reference; }
    private static List<string> ApplyOriginalRules(ModuleDefinition module, IEnumerable<string> dirs)
    {
        var applied = new List<string>();
        var harmonyPath = dirs.Select(d => Path.Combine(d, "0Harmony.dll")).FirstOrDefault(File.Exists);
        using var harmony = harmonyPath == null ? null : AssemblyDefinition.ReadAssembly(harmonyPath);
        foreach (var t in module.GetTypeReferences().Where(t => t.Scope?.Name == "MelonLoader" && t.Namespace == "Harmony" && !t.IsNested).ToArray()) {
            var target = harmony?.MainModule.GetType("HarmonyLib." + t.Name);
            if (target == null || target.GenericParameters.Count != t.GenericParameters.Count) continue;
            var imported = module.ImportReference(target); t.Namespace = imported.Namespace; t.Scope = imported.Scope;
            applied.Add("MelonHarmonyNamespace:" + t.FullName);
        }
        var unityPath = dirs.Select(d => Path.Combine(d, "UnityEngine.CoreModule.dll")).FirstOrDefault(File.Exists);
        using var unity = unityPath == null ? null : AssemblyDefinition.ReadAssembly(unityPath);
        var gameObject = unity?.MainModule.GetType("UnityEngine.GameObject");
        if (gameObject == null) return applied;
        foreach (var m in module.GetMemberReferences().OfType<MethodReference>().ToArray()) {
            if (m.DeclaringType.FullName == "UnityEngine.Transform" && m.Name == "FindChild"
                && m.HasThis && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.String"
                && m.ReturnType.FullName == "UnityEngine.Transform" && !m.HasGenericParameters
                && RewriteRules.Scope(m.DeclaringType) is "UnityEngine" or "UnityEngine.CoreModule")
            {
                var findTarget = unity!.MainModule.GetType("UnityEngine.Transform").Methods.Single(x => x.Name == "Find"
                    && x.Parameters.Count == 1 && x.Parameters[0].ParameterType.FullName == "System.String");
                m.Name = findTarget.Name; m.DeclaringType = module.ImportReference(findTarget.DeclaringType);
                applied.Add("TransformFindChild:" + m.FullName);
            }
            if (m.DeclaringType.FullName != "UnityEngine.GameObject" || m.DeclaringType is TypeSpecification || RewriteRules.Scope(m.DeclaringType) is not ("UnityEngine" or "UnityEngine.CoreModule") || !m.HasThis || m.ExplicitThis || m.HasGenericParameters || m is GenericInstanceMethod || m.CallingConvention != MethodCallingConvention.Default) continue;
            bool getter = m.Name == "get_active" && m.ReturnType.FullName == "System.Boolean" && m.Parameters.Count == 0;
            bool setter = m.Name == "set_active" && m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.Boolean";
            if (!getter && !setter) continue;
            var targetName = getter ? "get_activeSelf" : "SetActive";
            var target = gameObject.Methods.SingleOrDefault(x => x.Name == targetName && x.HasThis && !x.ExplicitThis && !x.HasGenericParameters && x.CallingConvention == MethodCallingConvention.Default && x.ReturnType.FullName == m.ReturnType.FullName && x.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(m.Parameters.Select(p => p.ParameterType.FullName)));
            if (target == null) continue;
            m.Name = target.Name; m.DeclaringType = module.ImportReference(target.DeclaringType);
            applied.Add((getter ? "GameObjectActiveGetter:" : "GameObjectActiveSetter:") + m.FullName);
        }
        return applied;
    }

    // Original CompatRewriter rules, including their distinct assembly/type gates.
    private static List<string> ApplyFaturyRules(ModuleDefinition module)
    {
        var applied = new List<string>();
        var isFatury = string.Equals(module.Assembly.Name.Name, "Fatury", StringComparison.Ordinal);
        foreach (var type in module.GetTypes())
        foreach (var method in type.Methods)
        {
            if (!method.HasBody) continue;
            // The original matches these method bodies by type/name/arity only.
            if (type.FullName == "Fatury.BwY" && method.Parameters.Count == 0
                && (method.Name == "GetHome" || method.Name == "GetFaturyHome"))
            {
                var fields = module.GetType("Fatury.Hj").Fields;
                method.Body.Instructions.Clear();
                method.Body.ExceptionHandlers.Clear();
                method.Body.Variables.Clear();
                if (method.Name == "GetHome")
                {
                    method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldsfld, fields.Single(f => f.Name == "cW")));
                    method.Body.Instructions.Add(Instruction.Create(OpCodes.Call, ImportGameApi(module, "GetFaturyContentHome")));
                }
                else
                {
                    method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldsfld, fields.Single(f => f.Name == "eq")));
                    method.Body.Instructions.Add(Instruction.Create(OpCodes.Stsfld, fields.Single(f => f.Name == "cW")));
                    method.Body.Instructions.Add(Instruction.Create(OpCodes.Call, ImportGameApi(module, "GetFaturyAssetsHome")));
                }
                method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                applied.Add("Resolved Fatury " + method.Name + " inside active Android Mod exports");
            }

            var paths = 0;
            var templates = 0;
            var finds = 0;
            foreach (var ins in method.Body.Instructions)
            {
                if (isFatury && ins.OpCode == OpCodes.Ldstr && ins.Operand is string path
                    && path.Length > 1 && path[0] == '\\'
                    && (type.FullName == "Fatury.zwE" || type.FullName == "Fatury.UILoadingBigPatch"
                        || type.FullName == "Fatury.ModMain" || type.FullName == "Fatury.ResLateLoadPatch"))
                {
                    ins.Operand = path.Replace('\\', '/');
                    paths++;
                }
                // This single-separator rule has no assembly-name gate in the original.
                if (type.FullName == "Fatury.zwE" && ins.OpCode == OpCodes.Ldstr
                    && ins.Operand is string separator && separator == "\\"
                    && ins.Next?.Operand is MethodReference concat
                    && concat.DeclaringType.FullName == "System.String" && concat.Name == "Concat")
                {
                    ins.Operand = "/";
                    paths++;
                }
                if (ins.Operand is not MethodReference call) continue;
                if (isFatury && call.DeclaringType.FullName == "UnityEngine.Resources"
                    && call.Name == "Load" && call.Parameters.Count == 1
                    && call is GenericInstanceMethod genericLoad)
                {
                    var replacement = new GenericInstanceMethod(ImportGameApi(module, "LoadFaturyTemplate"));
                    foreach (var argument in genericLoad.GenericArguments) replacement.GenericArguments.Add(argument);
                    ins.OpCode = OpCodes.Call;
                    ins.Operand = replacement;
                    templates++;
                    continue;
                }
                if (type.FullName.StartsWith("Fatury.", StringComparison.Ordinal)
                    && call.DeclaringType.FullName == "UnityEngine.Transform"
                    && call.Name == "Find" && call.Parameters.Count == 1)
                {
                    ins.OpCode = OpCodes.Call;
                    ins.Operand = ImportGameApi(module, "FindFaturyTransform");
                    finds++;
                }
            }
            if (paths > 0) applied.Add($"FaturyPathSeparators:{type.FullName}.{method.Name}x{paths}");
            if (templates > 0) applied.Add($"FaturyResourcesLoad:{type.FullName}.{method.Name}x{templates}");
            if (finds > 0) applied.Add($"FaturyTransformFind:{type.FullName}.{method.Name}x{finds}");
        }
        return applied;
    }

    // Verified schema drift between the game build a Mod was written against and this client.
    // MOD_Tc85Yz targets UINPCInfoProperty / UINPCInfoBase/Property; this build ships the same
    // panel as UINPCInfoUnitInfo / UINPCInfoBase/UnitInfo (UpdateUI, get_nPCInfo, goGroupRoot),
    // and exposes it as the UINPCInfo.uiUnitInfo field instead of a uiProperty property.
    // Only 2 of the Mod's 239 Assembly-CSharp references are affected, so this is a rename,
    // not a different game version. Each mapping is applied only when the replacement exists.
    private static readonly (string From, string To)[] KnownTypeRenames =
    [
        ("UINPCInfoProperty", "UINPCInfoUnitInfo"),
        ("UINPCInfoBase/Property", "UINPCInfoBase/UnitInfo")
    ];

    private static readonly (string Owner, string From, string To)[] KnownMemberRenames =
    [
        ("UINPCInfoBase/UnitInfo", "get_goInfoRoot", "get_goGroupRoot"),
        ("UINPCInfo", "get_uiProperty", "get_uiUnitInfo"),
        ("UINPCInfo", "get_uiProp", "get_uiUnitInfo"),
        ("UISwitchNPCInfoPropertyBase", "get_goGroupRoot", "get_goInfoRoot"),
        ("ModelRenderTexture", "Create", "CreateRenderTex")
    ];

    private static List<string> ApplyKnownGameRenames(ModuleDefinition module, IEnumerable<string> dirs)
    {
        var applied = new List<string>();
        var renamed = new Dictionary<string, TypeReference>(StringComparer.Ordinal);
        var references = module.GetTypeReferences().ToArray();
        foreach (var (from, to) in KnownTypeRenames)
        {
            if (!HasType(dirs, "Assembly-CSharp", to)) continue;
            foreach (var type in references.Where(t => t.FullName == from && RewriteRules.Scope(t) == "Assembly-CSharp").ToArray())
            {
                var slash = to.LastIndexOf('/');
                type.Name = slash >= 0 ? to[(slash + 1)..] : to;
                renamed[from] = type;
                applied.Add($"RenamedGameType:{from}->{to}");
            }
        }
        foreach (var (owner, from, to) in KnownMemberRenames)
        {
            if (!HasMethod(dirs, "Assembly-CSharp", owner, m => m.Name == to)) continue;
            foreach (var member in module.GetMemberReferences().OfType<MethodReference>()
                         .Where(m => m.DeclaringType.FullName == owner && m.Name == from).ToArray())
            {
                member.Name = to;
                applied.Add($"RenamedGameMember:{owner}::{from}->{to}");
            }
        }
        if (renamed.Count > 0)
        {
            // typeof(X) inside a custom attribute is serialised as an assembly-qualified type
            // NAME string, not as a TypeRef token, so renaming the TypeRef table alone leaves
            // the old name in the blob. HarmonyPatch(typeof(...)) therefore has to be rewritten
            // here as well, or attribute decoding still fails with the previous type name.
            var fixedArguments = RewriteAttributeTypeArguments(module, renamed);
            if (fixedArguments > 0) applied.Add($"RewroteAttributeTypeArguments:{fixedArguments}");
        }
        return applied;
    }

    private static int RewriteAttributeTypeArguments(ModuleDefinition module, Dictionary<string, TypeReference> renamed)
    {
        var changed = 0;
        foreach (var provider in AttributeProviders(module))
        {
            if (!provider.HasCustomAttributes) continue;
            foreach (var attribute in provider.CustomAttributes)
            {
                var arguments = attribute.ConstructorArguments;
                for (var i = 0; i < arguments.Count; i++)
                {
                    var replacement = RemapArgument(arguments[i], renamed, ref changed);
                    if (replacement.HasValue) arguments[i] = replacement.Value;
                }
                if (attribute.HasProperties) changed += RemapNamedArguments(attribute.Properties, renamed);
                if (attribute.HasFields) changed += RemapNamedArguments(attribute.Fields, renamed);
            }
        }
        return changed;
    }

    private static int RemapNamedArguments(Mono.Collections.Generic.Collection<Mono.Cecil.CustomAttributeNamedArgument> collection, Dictionary<string, TypeReference> renamed)
    {
        var changed = 0;
        var items = collection.ToArray();
        for (var i = 0; i < items.Length; i++)
        {
            var replacement = RemapArgument(items[i].Argument, renamed, ref changed);
            if (replacement.HasValue) collection[i] = new Mono.Cecil.CustomAttributeNamedArgument(items[i].Name, replacement.Value);
        }
        return changed;
    }

    private static CustomAttributeArgument? RemapArgument(CustomAttributeArgument argument, Dictionary<string, TypeReference> renamed, ref int changed)
    {
        if (argument.Value is TypeReference type)
        {
            if (!renamed.TryGetValue(type.FullName, out var target)) return null;
            changed++;
            return new CustomAttributeArgument(target, target);
        }
        if (argument.Value is CustomAttributeArgument[] array)
        {
            var touched = false;
            var copy = new CustomAttributeArgument[array.Length];
            for (var i = 0; i < array.Length; i++)
            {
                var replacement = RemapArgument(array[i], renamed, ref changed);
                copy[i] = replacement ?? array[i];
                touched |= replacement.HasValue;
            }
            return touched ? new CustomAttributeArgument(argument.Type, copy) : null;
        }
        return null;
    }

    private static IEnumerable<Mono.Cecil.ICustomAttributeProvider> AttributeProviders(ModuleDefinition module)
    {
        yield return module;
        if (module.Assembly != null) yield return module.Assembly;
        foreach (var type in Metadata.All(module.Types))
        {
            yield return type;
            if (type.HasGenericParameters) foreach (var parameter in type.GenericParameters) yield return parameter;
            foreach (var field in type.Fields) yield return field;
            foreach (var property in type.Properties) yield return property;
            foreach (var evt in type.Events) yield return evt;
            foreach (var method in type.Methods)
            {
                yield return method;
                if (method.HasGenericParameters) foreach (var parameter in method.GenericParameters) yield return parameter;
                foreach (var parameter in method.Parameters) yield return parameter;
            }
        }
    }

    // The Mod was compiled against a slightly different build for a handful of members: same
    // name, different parameter list. Each entry says how many extra arguments the newer overload
    // expects (and of which kind) or how many trailing arguments must be dropped.
    //   Push: 0 = nothing, 1 = false, 2 = null, 3 = address of a fresh local (out parameter)
    private static readonly (string Owner, string Name, int Args, int TargetArgs, string? FirstParam, int Push, int Pops)[] SignatureFixes =
    [
        ("WorldUnitMgr", "GetUnit", 2, 2, "IReadOnlyList`1", 0, 0),
        ("WorldUnitMgr", "AddUnit", 1, 2, null, 1, 0),
        ("ConfRoleCreateFeature", "RandomItem", 3, 4, null, 2, 0),
        ("PortraitModel", "CreateTexture", 6, 7, null, 1, 0),
        ("PortraitModel", "CreateTexture", 7, 8, null, 1, 0),
        ("UITextInfoLong", "InitData", 5, 4, null, 0, 1),
        ("UITownMarketBuy", "UpdateProp", 1, 2, null, 3, 0)
    ];

    private static List<string> ApplySignatureFixes(ModuleDefinition module, IEnumerable<string> dirs)
    {
        var applied = new List<string>();
        if (module.Assembly.Name.Name != "MOD_Tc85Yz") return applied;
        AssemblyDefinition? interop = null;
        try
        {
            foreach (var dir in dirs)
            {
                var path = Path.Combine(dir, "Assembly-CSharp.dll");
                if (!File.Exists(path)) continue;
                interop = AssemblyDefinition.ReadAssembly(path);
                break;
            }
            if (interop == null) { applied.Add("SignatureFix:no-interop"); return applied; }

            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var type in Metadata.All(module.Types))
            foreach (var method in type.Methods.Where(m => m.HasBody))
            {
                var il = method.Body.GetILProcessor();
                foreach (var instruction in method.Body.Instructions.ToArray())
                {
                    if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt)) continue;
                    if (instruction.Operand is not MethodReference reference) continue;
                    var owner = reference.DeclaringType.FullName;
                    var fix = SignatureFixes.FirstOrDefault(f => f.Owner == owner && f.Name == reference.Name
                        && f.Args == reference.Parameters.Count);
                    if (fix.Name == null) continue;
                    var target = ResolveInteropMethod(interop.MainModule, fix.Owner, fix.Name, fix.TargetArgs, fix.FirstParam);
                    if (target == null) continue;
                    var imported = module.ImportReference(target);
                    switch (fix.Push)
                    {
                        case 1: il.InsertBefore(instruction, il.Create(OpCodes.Ldc_I4_0)); break;
                        case 2: il.InsertBefore(instruction, il.Create(OpCodes.Ldnull)); break;
                        case 3:
                            var slot = new VariableDefinition(module.TypeSystem.Int32);
                            method.Body.Variables.Add(slot);
                            il.InsertBefore(instruction, il.Create(OpCodes.Ldloca_S, slot));
                            break;
                    }
                    for (var i = 0; i < fix.Pops; i++) il.InsertBefore(instruction, il.Create(OpCodes.Pop));
                    instruction.Operand = imported;
                    var key = fix.Owner + "." + fix.Name;
                    counts[key] = counts.GetValueOrDefault(key) + 1;
                }
            }
            foreach (var pair in counts.OrderBy(p => p.Key, StringComparer.Ordinal)) applied.Add($"SignatureFix:{pair.Key}x{pair.Value}");
            return applied;
        }
        catch (Exception e) { applied.Add("SignatureFix:failed:" + e.Message); return applied; }
        finally { interop?.Dispose(); }
    }

    private static MethodDefinition? ResolveInteropMethod(ModuleDefinition interop, string ownerType, string name, int args, string? firstParam)
    {
        var type = Metadata.All(interop.Types).FirstOrDefault(t => t.FullName == ownerType);
        if (type == null) return null;
        var candidates = type.Methods.Where(m => m.Name == name && m.Parameters.Count == args).ToArray();
        if (candidates.Length == 0) return null;
        if (firstParam != null)
        {
            var narrowed = candidates.Where(m => m.Parameters[0].ParameterType.FullName.Contains(firstParam)).ToArray();
            if (narrowed.Length > 0) return narrowed[0];
        }
        return candidates[0];
    }

    // UnityEngine.Video members this build's interop never generated; each is still an engine
    // icall, so the call is redirected to NativeVideo, which resolves and invokes it natively.
    private static readonly (string Name, int Args, string Helper)[] VideoShims =
    [
        ("get_texture", 0, "VideoTexture"), ("get_url", 0, "VideoUrl"), ("get_isPrepared", 0, "VideoIsPrepared"),
        ("get_isPlaying", 0, "VideoIsPlaying"), ("get_isLooping", 0, "VideoIsLooping"),
        ("get_playOnAwake", 0, "VideoPlayOnAwake"), ("get_skipOnDrop", 0, "VideoSkipOnDrop"),
        ("get_source", 0, "VideoGetSource"), ("get_renderMode", 0, "VideoGetRenderMode"),
        ("get_width", 0, "VideoWidth"), ("get_height", 0, "VideoHeight"), ("get_frame", 0, "VideoFrame"),
        ("get_frameCount", 0, "VideoFrameCount"), ("get_frameRate", 0, "VideoFrameRate"),
        ("get_playbackSpeed", 0, "VideoPlaybackSpeed"), ("get_time", 0, "VideoTime"),
        ("get_length", 0, "VideoLength"), ("get_targetTexture", 0, "VideoTargetTexture"),
        ("get_targetMaterialRenderer", 0, "VideoTargetRenderer"),
        ("get_targetMaterialProperty", 0, "VideoTargetMaterialProperty"),
        ("set_url", 1, "SetVideoUrl"), ("set_isLooping", 1, "SetVideoIsLooping"),
        ("set_playOnAwake", 1, "SetVideoPlayOnAwake"), ("set_skipOnDrop", 1, "SetVideoSkipOnDrop"),
        ("set_source", 1, "SetVideoSource"), ("set_renderMode", 1, "SetVideoRenderMode"),
        ("set_playbackSpeed", 1, "SetVideoPlaybackSpeed"), ("set_targetTexture", 1, "SetVideoTargetTexture"),
        ("Prepare", 0, "VideoPrepare"), ("Play", 0, "VideoPlay"), ("Pause", 0, "VideoPause"), ("Stop", 0, "VideoStop")
    ];

    private static List<string> ApplyVideoShims(ModuleDefinition module)
    {
        var applied = new List<string>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var type in Metadata.All(module.Types))
        foreach (var method in type.Methods.Where(m => m.HasBody))
        {
            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt)) continue;
                if (instruction.Operand is not MethodReference reference) continue;
                if (reference.DeclaringType?.FullName != "UnityEngine.Video.VideoPlayer") continue;
                var shim = VideoShims.FirstOrDefault(v => v.Name == reference.Name && v.Args == reference.Parameters.Count);
                if (shim.Helper == null) continue;
                instruction.OpCode = OpCodes.Call;
                instruction.Operand = ImportGameApi(module, shim.Helper);
                counts[shim.Helper] = counts.GetValueOrDefault(shim.Helper) + 1;
            }
        }
        foreach (var pair in counts.OrderBy(p => p.Key, StringComparer.Ordinal)) applied.Add($"VideoShim:{pair.Key}x{pair.Value}");
        return applied;
    }

    // A Mod built against another prefab layout assumes a Text/Image at a fixed child index.
    // Here those lookups return null and the following callvirt throws, which aborts the whole
    // method — MOD_Tc85Yz loses its NPC interaction buttons exactly this way. Redirect the
    // fragile Unity UI calls to null-safe helpers with an identical stack shape.
    private static readonly (string Owner, string Name, int Parameters, string Helper, int Arity)[] UiShims =
    [
        ("UnityEngine.Transform", "GetChild", 1, "GetChildSafe", 0),
        ("UnityEngine.Component", "get_gameObject", 0, "GetGameObjectSafe", 0),
        ("UnityEngine.GameObject", "SetActive", 1, "SetActiveSafe", 0),
        ("UnityEngine.Object", "set_name", 1, "SetNameSafe", 0),
        ("UnityEngine.UI.Text", "set_text", 1, "SetTextSafe", 0),
        ("UnityEngine.UI.Image", "set_sprite", 1, "SetSpriteSafe", 0),
        ("UnityEngine.UI.Image", "SetNativeSize", 0, "SetNativeSizeSafe", 0),
        ("UnityEngine.UI.Button", "get_onClick", 0, "GetOnClickSafe", 0),
        ("UnityEngine.Events.UnityEvent", "AddListener", 1, "AddListenerSafe", 0),
        ("UnityEngine.Component", "GetComponent", 0, "GetComponentSafe", 1),
        ("UnityEngine.GameObject", "GetComponentInChildren", 0, "GetComponentInChildrenSafe", 1),
        ("UnityEngine.GameObject", "AddComponent", 0, "AddComponentSafe", 1),
        // Removed from this build; the Mod only reads these to toggle/hide UI, so hand back null.
        ("WorldUnitMgr", "get_allUnit", 0, "GetAllUnitsSafe", 0),
        ("UINPCInfoBase/UnitInfo", "get_goButton3", 0, "NullGameObject", 0),
        ("ConfRoleDressEx", "GetItem", 1, "DressItemSafe", 0),
        ("UIModDressBase", "get_btnDel", 0, "NullButton", 0),
        ("UICreatePlayerBase/Facade", "get_textSex", 0, "NullText", 0)
    ];

    private static List<string> ApplyUiNullSafety(ModuleDefinition module)
    {
        var applied = new List<string>();
        if (module.Assembly.Name.Name != "MOD_Tc85Yz") return applied;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var type in Metadata.All(module.Types))
        foreach (var method in type.Methods.Where(m => m.HasBody))
        {
            foreach (var instruction in method.Body.Instructions.ToArray())
            {
                if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt)) continue;
                if (instruction.Operand is not MethodReference reference) continue;
                var generic = reference as GenericInstanceMethod;
                var element = generic?.ElementMethod ?? reference;
                var shim = UiShims.FirstOrDefault(s => s.Owner == element.DeclaringType.FullName
                    && s.Name == element.Name && s.Parameters == element.Parameters.Count && s.Arity == element.GenericParameters.Count);
                if (shim.Helper == null) continue;
                MethodReference target;
                if (shim.Arity == 0)
                {
                    target = ImportGameApi(module, shim.Helper);
                }
                else
                {
                    if (generic == null) continue;
                    var definition = typeof(GameApi).GetMethods(BindingFlags.Public | BindingFlags.Static)
                        .First(m => m.Name == shim.Helper && m.IsGenericMethodDefinition);
                    var instance = new GenericInstanceMethod(module.ImportReference(definition));
                    foreach (var argument in generic.GenericArguments) instance.GenericArguments.Add(module.ImportReference(argument));
                    target = instance;
                }
                instruction.OpCode = OpCodes.Call;
                instruction.Operand = target;
                counts[shim.Helper] = counts.GetValueOrDefault(shim.Helper) + 1;
            }
        }
        foreach (var pair in counts.OrderBy(p => p.Key, StringComparer.Ordinal)) applied.Add($"NullSafeCall:{pair.Key}x{pair.Value}");
        return applied;
    }

    // Temporary, marker-gated instrumentation for a Mod method that throws without a usable
    // stack. Inserts "trace <method> @IL_xxxx -> <callee>" before every call in the target
    // method so the next failure lands on an exact instruction. Off unless
    // ModExportData/ModBridge/il-trace.on exists.
    private static readonly (string Type, string Method)[] TracedMethods =
    [
        ("MOD_Tc85Yz.EvilFall.EvilFall", "HandleNpcShowNpcFall"),
        ("MOD_Tc85Yz.EvilFall.EvilFall", "HandleNpcShowEvilFall"),
        ("MOD_Tc85Yz.BringUp", "ModiferNpcInfo")
    ];

    private static List<string> ApplyInstructionTrace(ModuleDefinition module)
    {
        var applied = new List<string>();
        var root = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
        var markerFile = string.IsNullOrEmpty(root) ? null : Path.Combine(root, "ModBridge", "il-trace.on");
        if (markerFile == null || !File.Exists(markerFile)) return applied;
        var log = ImportGameApi(module, "Log");
        foreach (var type in Metadata.All(module.Types))
        foreach (var method in type.Methods.Where(m => m.HasBody))
        {
            if (!TracedMethods.Any(t => t.Type == type.FullName && t.Method == method.Name)) continue;
            var processor = method.Body.GetILProcessor();
            var count = 0;
            foreach (var instruction in method.Body.Instructions.ToArray())
            {
                if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Newobj)) continue;
                processor.InsertBefore(instruction, Instruction.Create(OpCodes.Ldstr, $"trace {method.Name} @IL_{instruction.Offset:x4} -> {instruction.Operand}"));
                processor.InsertBefore(instruction, Instruction.Create(OpCodes.Call, log));
                count++;
            }
            applied.Add($"TracedInstructions:{type.FullName}.{method.Name}x{count}");
        }
        return applied;
    }

    // Original launcher parity: a Mod can ship a MonoBehaviour that declares an optional
    // Unity module interface it does not actually need (e.g. a leftover UI Toolkit marker).
    // The Android build has no UnityEngine.UIElementsModule, so System.Reflection.GetTypes()
    // on such an assembly dies with FileNotFoundException before ModMain is ever reached.
    // Original rule: only a dormant, unreferenced component loses such a marker, and only
    // when the interface cannot be resolved on this platform.
    private static List<string> ApplyOptionalUiElementsRule(ModuleDefinition module)
    {
        var applied = new List<string>();
        var removed = 0;
        foreach (var component in Metadata.All(module.Types).Where(IsDormantComponent).ToArray())
        {
            var markers = component.Interfaces
                .Where(i => i.InterfaceType.FullName == "UnityEngine.UIElements.IPointerEvent").ToArray();
            if (markers.Length == 0) continue;
            if (ReferencedByCode(module, component)) continue;
            foreach (var marker in markers)
            {
                if (Resolves(marker.InterfaceType)) continue;
                component.Interfaces.Remove(marker);
                removed++;
            }
        }
        if (removed > 0) applied.Add($"UnavailableUiElementsMarkersOnUnreferencedDormantComponentsOmitted:{removed}; active component dependencies retained");
        return applied;
    }

    private static bool IsDormantComponent(TypeDefinition type)
        => type.BaseType?.FullName == "UnityEngine.MonoBehaviour"
           && !type.HasFields && !type.HasProperties && !type.HasEvents && !type.HasCustomAttributes
           && !type.Methods.Any(m => m.Name == ".cctor" || m.HasOverrides);

    private static bool Resolves(TypeReference type)
    {
        try { return type.Resolve() != null; }
        catch (AssemblyResolutionException) { return false; }
        catch (ResolutionException) { return false; }
    }

    private static bool ReferencedByCode(ModuleDefinition module, TypeDefinition component)
    {
        var full = component.FullName;
        var plus = full.Replace('/', '+');
        var name = component.Name;
        foreach (var type in Metadata.All(module.Types))
        {
            foreach (var field in type.Fields) if (SameType(field.FieldType, full)) return true;
            foreach (var property in type.Properties) if (SameType(property.PropertyType, full)) return true;
            foreach (var method in type.Methods)
            {
                if (SameType(method.ReturnType, full)) return true;
                foreach (var parameter in method.Parameters) if (SameType(parameter.ParameterType, full)) return true;
                if (!method.HasBody) continue;
                foreach (var variable in method.Body.Variables) if (SameType(variable.VariableType, full)) return true;
                foreach (var instruction in method.Body.Instructions)
                {
                    if (OperandMentions(instruction.Operand, full)) return true;
                    if (instruction.OpCode == OpCodes.Ldstr && instruction.Operand is string text
                        && (text == full || text == plus || text == name)) return true;
                }
            }
        }
        return false;
    }

    // Original expands method/field operands into their declaring type and signature types,
    // so a component used only through newobj/call/ldfld still counts as referenced.
    private static bool OperandMentions(object? operand, string full) => operand switch
    {
        TypeReference type => SameType(type, full),
        MethodReference method => SameType(method.DeclaringType, full) || SameType(method.ReturnType, full)
            || method.Parameters.Any(p => SameType(p.ParameterType, full))
            || (method is GenericInstanceMethod genericArgument && genericArgument.GenericArguments.Any(a => SameType(a, full))),
        FieldReference field => SameType(field.DeclaringType, full) || SameType(field.FieldType, full),
        _ => false
    };

    private static bool SameType(TypeReference type, string full)
    {
        foreach (var part in Types(type)) if (part.FullName == full) return true;
        return false;
    }

    private static IEnumerable<TypeReference> Types(TypeReference type)
    {
        if (type is GenericInstanceType generic)
        {
            foreach (var part in Types(generic.ElementType)) yield return part;
            foreach (var argument in generic.GenericArguments) foreach (var part in Types(argument)) yield return part;
            yield break;
        }
        if (type is TypeSpecification specification)
        {
            foreach (var part in Types(specification.ElementType)) yield return part;
            yield break;
        }
        yield return type;
    }

    private static MethodReference ImportGameApi(ModuleDefinition module, string name)
    {
        // Helpers live in GameApi (UI shims) and NativeVideo (engine icalls); look in both so a
        // rule can name either without caring where it is implemented.
        var helper = typeof(GameApi).GetMethod(name, BindingFlags.Public | BindingFlags.Static)
            ?? typeof(NativeVideo).GetMethod(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingMethodException(typeof(GameApi).FullName + "/" + typeof(NativeVideo).FullName, name);
        return module.ImportReference(helper);
    }

    private static List<string> ApplyModOrderRule(ModuleDefinition module)
    {
        var applied = new List<string>();
        foreach (var type in module.GetTypes())
        foreach (var method in type.Methods)
        {
            if (!method.HasBody) continue;
            var count = 0;
            foreach (var ins in method.Body.Instructions)
            {
                // FrameworkCompat.Map keys only on declaring type, name and arity.
                if (ins.Operand is not MethodReference call || call.DeclaringType.FullName != "ModMgr"
                    || call.Name != "GetLoadOrderData" || call.Parameters.Count != 0) continue;
                ins.OpCode = OpCodes.Call;
                ins.Operand = ImportGameApi(module, "GetActiveModOrder");
                count++;
            }
            if (count > 0) applied.Add($"ModMgrGetLoadOrderData:{type.FullName}.{method.Name}x{count}");
        }
        return applied;
    }
}
