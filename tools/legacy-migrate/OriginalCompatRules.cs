using Mono.Cecil;

// Narrow, metadata-only rules established from current original BridgeRuntime IL.
// No target assembly is executed. GameObject setter bypasses the original trivial
// FrameworkUnityApi.SetActive shim by retaining the equivalent instance call.
internal static class OriginalCompatRules
{
    internal sealed record AppliedRule(string Rule, string Token, string Source, string SourceAssembly, string Target, string TargetAssembly, string Evidence, string Implementation);

    internal static List<AppliedRule> Apply(ModuleDefinition module, IEnumerable<string> searchDirectories)
    {
        var applied = new List<AppliedRule>();
        var dependencies = new List<AssemblyDefinition>();
        try
        {
            foreach (var directory in searchDirectories.Distinct())
            {
                foreach (var name in new[] { "0Harmony.dll", "UnityEngine.CoreModule.dll" })
                {
                    var path = Path.Combine(directory, name);
                    if (!File.Exists(path)) continue;
                    var dependency = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { InMemory = true, ReadSymbols = false });
                    if (dependencies.Any(a => a.Name.Name == dependency.Name.Name)) dependency.Dispose();
                    else dependencies.Add(dependency);
                }
            }
            string Scope(TypeReference type) => type.Scope is AssemblyNameReference reference ? reference.Name : "";
            var harmony = dependencies.FirstOrDefault(a => a.Name.Name == "0Harmony");
            foreach (var type in module.GetTypeReferences().ToArray())
            {
                if (Scope(type) != "MelonLoader" || type.Namespace != "Harmony") continue;
                var target = harmony?.MainModule.GetType("HarmonyLib." + type.Name);
                if (target == null || target.GenericParameters.Count != type.GenericParameters.Count || type.IsNested) continue;
                var source = type.FullName;
                var imported = module.ImportReference(target);
                type.Namespace = imported.Namespace;
                type.Scope = imported.Scope;
                applied.Add(new("MelonHarmonyNamespace", type.MetadataToken.ToString(), source, "MelonLoader", type.FullName, "0Harmony", "BridgeRuntime 0x0600004B IL_0263..02A3", "Original TypeRef namespace/scope rule; target type must exist"));
            }
            var engine = dependencies.FirstOrDefault(a => a.Name.Name == "UnityEngine.CoreModule");
            var gameObject = engine?.MainModule.GetType("UnityEngine.GameObject");
            if (gameObject == null) return applied;
            foreach (var method in module.GetMemberReferences().OfType<MethodReference>().ToArray())
            {
                var sourceScope = Scope(method.DeclaringType);
                if (sourceScope is not ("UnityEngine" or "UnityEngine.CoreModule") || method.DeclaringType.FullName != "UnityEngine.GameObject" || method.DeclaringType is TypeSpecification || !method.HasThis || method.ExplicitThis || method.HasGenericParameters || method is GenericInstanceMethod || method.CallingConvention != MethodCallingConvention.Default) continue;
                bool getter = method.Name == "get_active" && method.ReturnType.FullName == "System.Boolean" && method.Parameters.Count == 0;
                bool setter = method.Name == "set_active" && method.ReturnType.FullName == "System.Void" && method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName == "System.Boolean";
                if (!getter && !setter) continue;
                var targetName = getter ? "get_activeSelf" : "SetActive";
                var target = gameObject.Methods.SingleOrDefault(m => m.Name == targetName && m.HasThis && !m.ExplicitThis && !m.HasGenericParameters && m.CallingConvention == MethodCallingConvention.Default && m.ReturnType.FullName == method.ReturnType.FullName && m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(method.Parameters.Select(p => p.ParameterType.FullName)));
                if (target == null) continue;
                var source = method.FullName;
                var token = method.MetadataToken.ToString();
                method.Name = target.Name;
                method.DeclaringType = module.ImportReference(target.DeclaringType);
                applied.Add(new(getter ? "GameObjectActiveGetter" : "GameObjectActiveSetter", token, source, sourceScope, method.FullName, engine!.Name.Name, getter ? "BridgeRuntime 0x0600004B IL_1A1D..1A87" : "BridgeRuntime 0x060000C1 IL_0000..0008; CompatApiAttribute(GameObject,set_active,1)", getter ? "Original direct getter retarget" : "Equivalent simplification: original static shim invokes instance SetActive(bool); preserve source call opcode"));
            }
            return applied;
        }
        finally { foreach (var dependency in dependencies) dependency.Dispose(); }
    }
}
