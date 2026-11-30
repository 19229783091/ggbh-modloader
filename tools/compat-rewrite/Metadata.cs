using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class Metadata
{
    internal sealed record AssemblyInfo(string Name, AssemblyDefinition Assembly) : IDisposable { public void Dispose()=>Assembly.Dispose(); }
    internal static Dictionary<string,AssemblyDefinition> Load(IEnumerable<string> dirs, ReaderParameters rp)
    {
        var result=new Dictionary<string,AssemblyDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach(var d in dirs.Distinct()) if(Directory.Exists(d)) foreach(var f in Directory.EnumerateFiles(d,"*.dll")) try {
            var a=AssemblyDefinition.ReadAssembly(f,rp); if(result.ContainsKey(a.Name.Name))a.Dispose();else result[a.Name.Name]=a;
        } catch { }
        return result;
    }
    internal static IEnumerable<TypeDefinition> All(IEnumerable<TypeDefinition> ts){foreach(var t in ts){yield return t;foreach(var n in All(t.NestedTypes))yield return n;}}
    internal static string Scope(TypeReference t){while(t is TypeSpecification s)t=s.ElementType;while(t.DeclaringType!=null)t=t.DeclaringType;return t.Scope is AssemblyNameReference a?a.Name:t.Scope is ModuleDefinition m?m.Assembly.Name.Name:t.Scope?.Name??"";}
    internal static string Canon(TypeReference t)=>t switch{GenericParameter g=>(g.Type==GenericParameterType.Method?"!!":"!")+g.Position,GenericInstanceType g=>Canon(g.ElementType)+"<"+string.Join(",",g.GenericArguments.Select(Canon))+">",ByReferenceType b=>Canon(b.ElementType)+"&",PointerType p=>Canon(p.ElementType)+"*",ArrayType a=>Canon(a.ElementType)+"["+new string(',',a.Rank-1)+"]",_=>t.FullName};
    internal static TypeDefinition? Resolve(TypeReference tr,Dictionary<string,AssemblyDefinition> deps)
    { while(tr is TypeSpecification s)tr=s.ElementType; return deps.TryGetValue(Scope(tr),out var a)?All(a.MainModule.Types).FirstOrDefault(t=>t.FullName==tr.FullName):null; }
    internal sealed record MemberCheck(string Assembly,string Member,string Status,string[] Candidates);
    internal static List<MemberCheck> Check(ModuleDefinition module,Dictionary<string,AssemblyDefinition> deps)
    {
        var result=new List<MemberCheck>();
        foreach(var mr in module.GetMemberReferences()){
            var scope=Scope(mr.DeclaringType);if(scope==module.Assembly.Name.Name||scope is "mscorlib" or "netstandard" or "System" or "System.Core"||scope.StartsWith("System.",StringComparison.Ordinal)||scope.StartsWith("Microsoft.",StringComparison.Ordinal))continue;
            var td=Resolve(mr.DeclaringType,deps);if(td==null){result.Add(new MemberCheck(scope,mr.FullName,deps.ContainsKey(scope)?"MISSING_TYPE":"MISSING_ASSEMBLY",[]));continue;}
            var candidates=new List<string>();var found=false;
            var current=td;var currentRef=mr.DeclaringType;var seen=new HashSet<string>();
            while(current!=null&&seen.Add(current.FullName)){
                var typeArgs=currentRef is GenericInstanceType gi?gi.GenericArguments.ToArray():null;
                string C(TypeReference t)=>t is GenericParameter gp&&gp.Type==GenericParameterType.Type&&typeArgs!=null&&gp.Position<typeArgs.Length?Canon(typeArgs[gp.Position]):Canon(t);
                if(mr is MethodReference mm)foreach(var cm in current.Methods.Where(x=>x.Name==mm.Name)){candidates.Add(cm.FullName);if(cm.HasThis==mm.HasThis&&cm.GenericParameters.Count==mm.GenericParameters.Count&&C(cm.ReturnType)==C(mm.ReturnType)&&cm.Parameters.Count==mm.Parameters.Count&&cm.Parameters.Select(p=>C(p.ParameterType)).SequenceEqual(mm.Parameters.Select(p=>C(p.ParameterType))))found=true;}
                if(mr is FieldReference ff)foreach(var cf in current.Fields.Where(x=>x.Name==ff.Name)){candidates.Add(cf.FullName);if(C(cf.FieldType)==C(ff.FieldType))found=true;}
                if(found||current.BaseType==null||mr.Name==".ctor")break;currentRef=current.BaseType;current=Resolve(currentRef,deps);
            }
            result.Add(new MemberCheck(scope,mr.FullName,found?"MATCH":"MISSING_MEMBER_OR_SIGNATURE",found?[]:candidates.Distinct().ToArray()));
        }
        return result;
    }
    internal static string[] ValidateBodies(ModuleDefinition module)
    {
        var errors=new List<string>();
        foreach(var m in All(module.Types).SelectMany(t=>t.Methods).Where(m=>m.HasBody)){
            var set=m.Body.Instructions.ToHashSet();
            foreach(var i in m.Body.Instructions){if(i.Operand is Instruction target&&!set.Contains(target))errors.Add($"{m.FullName}: dead branch target IL_{target.Offset:x4}");if(i.Operand is Instruction[] targets)foreach(var x in targets)if(!set.Contains(x))errors.Add($"{m.FullName}: dead switch target IL_{x.Offset:x4}");}
            foreach(var eh in m.Body.ExceptionHandlers)if(!set.Contains(eh.TryStart)||!set.Contains(eh.HandlerStart))errors.Add($"{m.FullName}: dead EH target");
        }
        return errors.ToArray();
    }
}
