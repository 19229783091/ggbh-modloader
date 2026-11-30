using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;

class HarmonyApiCheck
{
    static IEnumerable<TypeDefinition> Walk(IEnumerable<TypeDefinition> ts) { foreach(var t in ts) { yield return t; foreach(var n in Walk(t.NestedTypes)) yield return n; } }
    static int Main(string[] args)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(args[1]);
        resolver.AddSearchDirectory(System.IO.Path.GetDirectoryName(args[0]));
        var assembly=AssemblyDefinition.ReadAssembly(args[0],new ReaderParameters{AssemblyResolver=resolver});
        var refs=new Dictionary<string,MemberReference>();
        foreach(var t in Walk(assembly.MainModule.Types)) foreach(var m in t.Methods.Where(m=>m.HasBody)) foreach(var ins in m.Body.Instructions)
            if(ins.Operand is MemberReference mr && (mr.DeclaringType?.Scope?.Name is "0Harmony" || mr.DeclaringType?.Scope?.Name?.StartsWith("MonoMod") == true || mr.DeclaringType?.Scope?.Name?.StartsWith("Mono.Cecil") == true)) refs[mr.FullName]=mr;
        int missing=0;
        foreach(var pair in refs.OrderBy(p=>p.Key)) {
            try {
                IMemberDefinition? def=pair.Value switch { MethodReference m=>m.Resolve(), FieldReference f=>f.Resolve(), TypeReference t=>t.Resolve(), _=>null };
                if(def==null) {missing++;Console.WriteLine("MISSING "+pair.Key);continue;}
                var owner=def.DeclaringType.Module.Assembly.Name;
                bool visible=def switch{MethodDefinition m=>m.IsPublic,FieldDefinition f=>f.IsPublic,TypeDefinition t=>t.IsPublic||t.IsNestedPublic,_=>false};
                Console.WriteLine($"FOUND public={visible} [{owner.Name},{owner.Version}] {pair.Key}");
            } catch(Exception e){ missing++;Console.WriteLine("MISSING "+pair.Key+" :: "+e.GetType().Name+" "+e.Message); }
        }
        Console.WriteLine($"CHECKED {refs.Count} MISSING {missing}");
        return missing==0?0:1;
    }
}
