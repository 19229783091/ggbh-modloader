using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Text.Json;

internal static class Fixtures
{
    internal static int Run(string helperPath,string directory)
    {
        Directory.CreateDirectory(directory);
        using var helper=AssemblyDefinition.ReadAssembly(helperPath);
        using var a=AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("CompatFixtures",new Version(1,0)),"CompatFixtures",ModuleKind.Dll);
        var mod=a.MainModule;var td=new TypeDefinition("Tests","PositiveAndNegative",TypeAttributes.Public,mod.TypeSystem.Object);mod.Types.Add(td);
        TypeReference Type(string name,string scope="Assembly-CSharp"){
            if(name=="System.Void")return mod.TypeSystem.Void;if(name=="System.Boolean")return mod.TypeSystem.Boolean;if(name=="System.String")return mod.TypeSystem.String;if(name=="System.Int32")return mod.TypeSystem.Int32;if(name=="System.UInt16")return mod.TypeSystem.UInt16;if(name=="System.Single")return mod.TypeSystem.Single;
            var dot=name.LastIndexOf('.');return new TypeReference(dot<0?"":name[..dot],dot<0?name:name[(dot+1)..],mod,new AssemblyNameReference(scope,new Version(0,0)));}
        MethodDefinition Add(string test,RewriteRules.Rule r,string? bad=null){
            var scope=r.Owner.StartsWith("UnityEngine.Video.")?"UnityEngine.VideoModule":r.Owner=="UnityEngine.Canvas"?"UnityEngine.UIModule":r.Owner=="UnityEngine.AudioSource"?"UnityEngine.AudioModule":r.Owner=="System.Reflection.Assembly"?"System.Private.CoreLib":r.Owner=="MelonLoader.MelonLogger"?"MelonLoader":"Assembly-CSharp";
            var owner=Type(r.Owner,bad=="scope"?"WrongAssembly":scope);
            var mr=new MethodReference(r.Name,Type(r.Return),owner){HasThis=bad=="static"?!r.Instance:r.Instance};
            foreach(var p in r.Parameters)mr.Parameters.Add(new ParameterDefinition(Type(p)));
            if(bad=="param"&&mr.Parameters.Count>0)mr.Parameters[0].ParameterType=mod.TypeSystem.Int64;
            if(bad=="return")mr.ReturnType=mod.TypeSystem.Int64;
            MethodReference operand=mr;
            if(r.Arity>0){var gp=new GenericParameter("T",mr);mr.GenericParameters.Add(gp);mr.ReturnType=gp;var gi=new GenericInstanceMethod(mr);gi.GenericArguments.Add(Type("UnityEngine.GameObject","UnityEngine.CoreModule"));operand=gi;}
            var m=new MethodDefinition(test,MethodAttributes.Public|MethodAttributes.Static,mod.TypeSystem.Void);td.Methods.Add(m);
            var il=m.Body.GetILProcessor();var isCtor=r.Mode=="ctor";
            if(mr.HasThis&&!isCtor)il.Emit(OpCodes.Ldnull);
            foreach(var p in mr.Parameters) {if(p.ParameterType.MetadataType==MetadataType.Int32||p.ParameterType.MetadataType==MetadataType.Boolean||p.ParameterType.MetadataType==MetadataType.UInt16)il.Emit(OpCodes.Ldc_I4_0);else if(p.ParameterType.MetadataType==MetadataType.Single)il.Emit(OpCodes.Ldc_R4,0f);else if(p.ParameterType.MetadataType==MetadataType.Int64)il.Emit(OpCodes.Ldc_I8,0L);else il.Emit(OpCodes.Ldnull);}
            var call=Instruction.Create(isCtor?OpCodes.Newobj:mr.HasThis?OpCodes.Callvirt:OpCodes.Call,operand);il.Append(call);
            if(isCtor||mr.ReturnType.MetadataType!=MetadataType.Void)il.Emit(OpCodes.Pop);il.Emit(OpCodes.Ret);return m;
        }
        var expected=new List<string>();
        foreach(var r in RewriteRules.Rules.Where(r=>!r.Parameters.Any(p=>p.Contains('`')))){
            var name="positive_"+expected.Count;Add(name,r);expected.Add(name);
            Add("negative_scope_"+expected.Count,r,"scope");Add("negative_static_"+expected.Count,r,"static");
            if(r.Arity==0)Add("negative_return_"+expected.Count,r,"return");
            if(r.Parameters.Length>0)Add("negative_param_"+expected.Count,r,"param");
        }
        var input=Path.Combine(directory,"fixture.original.dll");var output=Path.Combine(directory,"fixture.derived.dll");a.Write(input);
        var changes=RewriteRules.Apply(mod,helper.MainModule,(_,_)=>false);
        var errors=Metadata.ValidateBodies(mod).ToList();
        foreach(var name in expected)if(changes.Count(c=>c.Caller.Contains("::"+name+"("))!=1)errors.Add("positive missing "+name);
        var negativeChanges=changes.Where(c=>c.Caller.Contains("::negative_",StringComparison.Ordinal)).ToArray();
        if(negativeChanges.Length>0)errors.Add("negative matched: "+string.Join(";",negativeChanges.Select(c=>c.Caller+"=>"+c.Rule)));
        foreach(var c in changes){var m=td.Methods.Single(m=>m.FullName==c.Caller);var target=m.Body.Instructions.Select(i=>i.Operand).OfType<MethodReference>().Single();if(target.HasThis||target.Parameters.Count!=c.Pop)errors.Add("stack consumption "+c.Caller);if((target.ReturnType.MetadataType==MetadataType.Void?0:1)!=c.Push)errors.Add("stack return "+c.Caller);}
        a.Write(output);using var reread=AssemblyDefinition.ReadAssembly(output);errors.AddRange(Metadata.ValidateBodies(reread.MainModule));
        var boolSetter=helper.MainModule.GetType("GGBH.Compat.NativeApi").NestedTypes.Single(t=>t.Name=="BoolSetter").Methods.Single(m=>m.Name=="Invoke");
        if(boolSetter.Parameters[1].MarshalInfo?.NativeType!=NativeType.I1)errors.Add("bool I1 missing");
        var result=new{Positive=expected.Count,Negative=td.Methods.Count-expected.Count,Applied=changes.Count,BoolI1=boolSetter.Parameters[1].MarshalInfo?.NativeType.ToString(),Errors=errors,Passed=errors.Count==0,ExecutedFixture=false};
        File.WriteAllText(Path.Combine(directory,"test-results.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(result));return errors.Count==0?0:4;
    }
}
