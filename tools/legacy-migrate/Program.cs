using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Length < 3) { Console.Error.WriteLine("Usage: LegacyMigrate INPUT.dll RUNTIME.dll OUTDIR [dependency-directory ...]"); return 2; }
string input = Path.GetFullPath(args[0]), runtimePath = Path.GetFullPath(args[1]), outDir = Path.GetFullPath(args[2]);
Directory.CreateDirectory(outDir);
string output = Path.Combine(outDir, Path.GetFileNameWithoutExtension(input) + ".Interop15.dll");
if (input == output) throw new ArgumentException("Output must differ from input");
string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
var originalHash = Hash(input);
var resolver = new DefaultAssemblyResolver();
var searchDirs = args.Skip(3).Select(Path.GetFullPath).Prepend(Path.GetDirectoryName(runtimePath)!).Prepend(Path.GetDirectoryName(input)!).Distinct().ToArray();
foreach (var d in searchDirs) resolver.AddSearchDirectory(d);
var rp = new ReaderParameters { AssemblyResolver = resolver, InMemory = true, ReadSymbols = false };
using var asm = AssemblyDefinition.ReadAssembly(input, rp);
using var runtime = AssemblyDefinition.ReadAssembly(runtimePath, rp);
var mod = asm.MainModule;
IEnumerable<TypeDefinition> Flatten(IEnumerable<TypeDefinition> ts) { foreach (var t in ts) { yield return t; foreach (var n in Flatten(t.NestedTypes)) yield return n; } }
var runtimeTypes = Flatten(runtime.MainModule.Types).ToDictionary(t => t.FullName);
string Scope(TypeReference t) { while (t is TypeSpecification s) t = s.ElementType; while (t.DeclaringType != null) t = t.DeclaringType; return t.Scope is AssemblyNameReference ar ? ar.Name : t.Scope is ModuleDefinition md ? md.Assembly.Name.Name : t.Scope?.Name ?? ""; }
bool Legacy(TypeReference t) => Scope(t) is "UnhollowerBaseLib" or "UnhollowerRuntimeLib";
var oldRefs = mod.GetTypeReferences().Where(Legacy).ToArray();
var oldMembers = mod.GetMemberReferences().Where(m => Legacy(m.DeclaringType)).Select(m => m.FullName).Distinct().ToArray();
var refsBefore = mod.AssemblyReferences.Select(r => r.FullName).ToArray();
var mappings = new List<object>();
var unmapped = new List<string>();
var visited = new HashSet<TypeReference>(ReferenceEqualityComparer.Instance);
TypeDefinition? FindTarget(TypeReference tr) {
 var n = tr.FullName;
 var suffix = n.StartsWith("UnhollowerBaseLib.") ? n[18..] : n.StartsWith("UnhollowerRuntimeLib.") ? n["UnhollowerRuntimeLib.".Length..] : n;
 var names = new[] { "Il2CppInterop.Runtime." + suffix, "Il2CppInterop.Runtime.InteropTypes." + suffix, "Il2CppInterop.Runtime.InteropTypes.Arrays." + suffix, "Il2CppInterop.Runtime.Injection." + suffix, "Il2CppInterop.Runtime.Attributes." + suffix, "Il2CppInterop.Runtime.Runtime." + suffix };
 foreach (var name in names) if (runtimeTypes.TryGetValue(name, out var td)) return td;
 // Nested classes preserve their parent mapping and metadata arity.
 if (tr.DeclaringType != null) {
  var parent = FindTarget(tr.DeclaringType);
  return parent?.NestedTypes.FirstOrDefault(t => t.Name == tr.Name);
 }
 return null;
}
var targets = oldRefs.ToDictionary(t => t, FindTarget, (IEqualityComparer<TypeReference>)ReferenceEqualityComparer.Instance);
var targetScope = mod.AssemblyReferences.FirstOrDefault(r => r.Name == runtime.Name.Name);
if (targetScope == null) { targetScope = AssemblyNameReference.Parse(runtime.Name.FullName); mod.AssemblyReferences.Add(targetScope); }
void Rewrite(TypeReference tr) {
 if (!visited.Add(tr)) return;
 if (tr is TypeSpecification spec) { Rewrite(spec.ElementType); if (tr is GenericInstanceType gi) foreach (var a in gi.GenericArguments) Rewrite(a); return; }
 if (!targets.TryGetValue(tr, out var target)) { if (tr.DeclaringType != null) Rewrite(tr.DeclaringType); return; }
 string old = tr.FullName, oldScope = Scope(tr);
 if (target == null) { unmapped.Add(oldScope + ":" + old); return; }
 if (tr.DeclaringType != null) Rewrite(tr.DeclaringType);
 tr.Namespace = target.Namespace; tr.Name = target.Name;
 if (tr.DeclaringType == null) tr.Scope = targetScope;
 mappings.Add(new { SourceAssembly = oldScope, Source = old, Target = target.FullName, RuntimeAssembly = runtime.Name.FullName, Nested = target.IsNested, GenericArity = target.GenericParameters.Count });
}
foreach (var t in oldRefs) Rewrite(t);
// Each TypeRef table object is shared by signature/IL nodes. Cecil serializes new scopes
// through TypeSpec and MethodSpec recursively, preserving generic args, nested owners,
// array ranks, modifiers, byrefs, pointers, method generic parameters and custom attrs.
foreach (var ar in mod.AssemblyReferences.Where(r => r.Name is "UnhollowerBaseLib" or "UnhollowerRuntimeLib").ToArray())
 if (!mod.GetTypeReferences().Any(t => Scope(t) == ar.Name)) mod.AssemblyReferences.Remove(ar);
var appliedOriginalRules = OriginalCompatRules.Apply(mod, searchDirs);
asm.Write(output, new WriterParameters { WriteSymbols = false });
using var derived = AssemblyDefinition.ReadAssembly(output, rp);
var dm = derived.MainModule;
var remaining = dm.GetTypeReferences().Where(Legacy).Select(t => t.FullName).ToArray();
var deps = new Dictionary<string, AssemblyDefinition> { [runtime.Name.Name] = runtime, [derived.Name.Name] = derived };
foreach (var d in searchDirs) if (Directory.Exists(d)) foreach (var f in Directory.EnumerateFiles(d, "*.dll")) {
 try { var a = AssemblyDefinition.ReadAssembly(f, rp); if (!deps.TryAdd(a.Name.Name, a)) a.Dispose(); } catch { }
}
TypeDefinition? Resolve(TypeReference tr) {
 while (tr is TypeSpecification s) tr = s.ElementType;
 return deps.TryGetValue(Scope(tr), out var a) ? Flatten(a.MainModule.Types).FirstOrDefault(t => t.FullName == tr.FullName) : null;
}
string Canon(TypeReference t, IList<TypeReference>? typeArgs = null) {
 if (t is GenericParameter gp) return gp.Type == GenericParameterType.Type && typeArgs != null && gp.Position < typeArgs.Count ? Canon(typeArgs[gp.Position]) : (gp.Type == GenericParameterType.Method ? "!!" : "!") + gp.Position;
 if (t is GenericInstanceType g) return Canon(g.ElementType, typeArgs) + "<" + string.Join(",", g.GenericArguments.Select(a => Canon(a, typeArgs))) + ">";
 if (t is ArrayType a) return Canon(a.ElementType, typeArgs) + "[" + new string(',', a.Rank - 1) + "]";
 if (t is ByReferenceType b) return Canon(b.ElementType, typeArgs) + "&";
 if (t is PointerType p) return Canon(p.ElementType, typeArgs) + "*";
 if (t is OptionalModifierType o) return Canon(o.ElementType, typeArgs) + " modopt(" + Canon(o.ModifierType) + ")";
 if (t is RequiredModifierType r) return Canon(r.ElementType, typeArgs) + " modreq(" + Canon(r.ModifierType) + ")";
 return t.FullName;
}
string MethodKey(MethodReference m, IList<TypeReference>? ta = null) => m.Name + "`" + m.GenericParameters.Count + (m.HasThis ? " instance " : " static ") + Canon(m.ReturnType, ta) + "(" + string.Join(",", m.Parameters.Select(p => Canon(p.ParameterType, ta))) + ")";
string FieldKey(FieldReference f, IList<TypeReference>? ta = null) => f.Name + ":" + Canon(f.FieldType, ta);
var callers = new Dictionary<string, List<string>>();
foreach (var t in Flatten(dm.Types)) foreach (var m in t.Methods.Where(m => m.HasBody)) foreach (var i in m.Body.Instructions) if (i.Operand is MemberReference mr) {
 if (!callers.TryGetValue(mr.FullName, out var cs)) callers[mr.FullName] = cs = new();
 var loc = m.FullName + " IL_" + i.Offset.ToString("x4"); if (!cs.Contains(loc)) cs.Add(loc);
}
var memberChecks = new List<object>();
int good = 0, bad = 0;
foreach (var member in dm.GetMemberReferences()) {
 string scope = Scope(member.DeclaringType);
 if (scope == derived.Name.Name || scope is "mscorlib" or "netstandard" or "System" or "System.Core" || scope.StartsWith("System.") || scope.StartsWith("Microsoft.")) continue;
 var td = Resolve(member.DeclaringType);
 string status; var candidates = new List<string>(); bool found = false;
 if (td == null) status = deps.ContainsKey(scope) ? "MISSING_TYPE" : "MISSING_ASSEMBLY";
 else {
  var currentRef = member.DeclaringType; var current = td;
  var seen = new HashSet<string>();
  while (current != null && seen.Add(current.FullName)) {
   IList<TypeReference>? ta = currentRef is GenericInstanceType git ? git.GenericArguments.ToArray() : null;
   if (member is MethodReference mm) foreach (var cm in current.Methods.Where(x => x.Name == mm.Name)) { candidates.Add(cm.FullName); if (MethodKey(mm, member.DeclaringType is GenericInstanceType mg ? mg.GenericArguments.ToArray() : null) == MethodKey(cm, ta)) found = true; }
   if (member is FieldReference ff) foreach (var cf in current.Fields.Where(x => x.Name == ff.Name)) { candidates.Add(cf.FullName); if (FieldKey(ff, member.DeclaringType is GenericInstanceType fg ? fg.GenericArguments.ToArray() : null) == FieldKey(cf, ta)) found = true; }
   if (found || current.BaseType == null || member.Name == ".ctor") break;
   currentRef = current.BaseType; current = Resolve(currentRef);
  }
  status = found ? "MATCH" : "MISSING_MEMBER_OR_SIGNATURE";
 }
 if (found) good++; else bad++;
 memberChecks.Add(new { Assembly = scope, Member = member.FullName, Status = status, Candidates = found ? Array.Empty<string>() : candidates.ToArray(), Callers = callers.GetValueOrDefault(member.FullName, new()) });
}
var typeChecks = dm.GetTypeReferences().Where(t => { var s = Scope(t); return !(s == derived.Name.Name || s is "mscorlib" or "netstandard" or "System" or "System.Core" || s.StartsWith("System.") || s.StartsWith("Microsoft.")); }).Select(t => new { Assembly = Scope(t), Type = t.FullName, Status = Resolve(t) != null ? "MATCH" : deps.ContainsKey(Scope(t)) ? "MISSING_TYPE" : "MISSING_ASSEMBLY" }).ToArray();
var assemblyChecks = dm.AssemblyReferences.Select(r => new { Requested = r.FullName, Available = deps.TryGetValue(r.Name, out var a) ? a.Name.FullName : null, ExactIdentity = deps.TryGetValue(r.Name, out var b) && b.Name.FullName == r.FullName }).ToArray();
var injectionCalls = Flatten(dm.Types).SelectMany(t => t.Methods).Where(m => m.HasBody).SelectMany(m => m.Body.Instructions.Where(i => i.Operand is MethodReference mr && (mr.DeclaringType.FullName.Contains("ClassInjector") || mr.Name == "AddComponent")).Select(i => new { Method = m.FullName, Offset = i.Offset, Operand = i.Operand.ToString() })).ToArray();
var report = new { Input = input, InputSha256 = originalHash, Output = output, OutputSha256 = Hash(output), InputUnchanged = Hash(input) == originalHash, Runtime = runtimePath, RuntimeSha256 = Hash(runtimePath), RuntimeIdentity = runtime.Name.FullName, SearchDirectories = searchDirs, OriginalAssemblyReferences = refsBefore, AppliedOriginalRules = appliedOriginalRules, LegacyTypeMappings = mappings, LegacyOriginalMembers = oldMembers, UnmappedTypes = unmapped, RemainingLegacyTypeRefs = remaining, AssemblyChecks = assemblyChecks, TypeChecks = typeChecks, MemberChecks = memberChecks, MemberMatchCount = good, MemberGapCount = bad, InjectionCalls = injectionCalls, Verdict = "Metadata-derived candidate only. No runtime/ABI/ClassInjector/Harmony execution was performed. Exact signature matching is nominal, ignores assembly identity and constraints, and is not a runtime proof." };
File.WriteAllText(Path.Combine(outDir, "report.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
var text = new StringBuilder();
text.AppendLine($"Input SHA256 {originalHash}\nOutput {output}\nRuntime {runtime.Name.FullName}\nMapped TypeRefs {mappings.Count}; unmapped {unmapped.Count}; remaining {remaining.Length}\nExternal member nominal matches {good}; gaps {bad}\n");
foreach (var rule in appliedOriginalRules) text.AppendLine("AppliedOriginalRule " + JsonSerializer.Serialize(rule));
foreach (var t in typeChecks.Where(t => t.Status != "MATCH")) text.AppendLine($"{t.Status} {t.Assembly}: {t.Type}");
foreach (var c in memberChecks) text.AppendLine(JsonSerializer.Serialize(c));
text.AppendLine(report.Verdict);
File.WriteAllText(Path.Combine(outDir, "report.txt"), text.ToString());
Console.WriteLine(JsonSerializer.Serialize(new { output, originalHash, Mapped = mappings.Count, Unmapped = unmapped.Count, Remaining = remaining.Length, MemberMatches = good, MemberGaps = bad, Report = Path.Combine(outDir, "report.json") }, new JsonSerializerOptions { WriteIndented = true }));
return remaining.Length == 0 && unmapped.Count == 0 ? 0 : 3;
