using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class RewriteRules
{
    internal sealed record Change(string Caller, string CallerToken, int Offset, string Source, string Target, int Pop, int Push, string Rule);
    internal static IEnumerable<TypeDefinition> All(IEnumerable<TypeDefinition> types) { foreach(var t in types) { yield return t; foreach(var n in All(t.NestedTypes)) yield return n; } }
    internal static string Scope(TypeReference t) { while(t is TypeSpecification s)t=s.ElementType; while(t.DeclaringType!=null)t=t.DeclaringType; return t.Scope is AssemblyNameReference a?a.Name:t.Scope is ModuleDefinition m?m.Assembly.Name.Name:t.Scope?.Name??""; }
    internal static string Canon(TypeReference t) => t switch {
        GenericParameter g => (g.Type==GenericParameterType.Method?"!!":"!")+g.Position,
        GenericInstanceType g => Canon(g.ElementType)+"<"+string.Join(",",g.GenericArguments.Select(Canon))+">",
        ByReferenceType b => Canon(b.ElementType)+"&", PointerType p => Canon(p.ElementType)+"*",
        ArrayType a => Canon(a.ElementType)+"["+new string(',',a.Rank-1)+"]", _ => t.FullName };
    internal static string Key(MethodReference m)=>m.Name+"`"+m.GenericParameters.Count+" "+m.HasThis+" "+Canon(m.ReturnType)+"("+string.Join(",",m.Parameters.Select(p=>Canon(p.ParameterType)))+")";
    internal sealed record Rule(string Owner,string Name,bool Instance,string Return,string[] Parameters,string Helper,string Mode="normal",int Arity=0);
    internal static readonly Rule[] Rules = [
        new("ResMgr","Load",true,"!!0",["System.String"],"Load",Arity:1),
        new("ResMgr","Load",true,"UnityEngine.Object",["System.String"],"Load"),
        new("ModelRenderTexture",".ctor",true,"System.Void",["UnityEngine.GameObject","UnityEngine.UI.RawImage","UnityEngine.Vector2"],"CreateModelTexture","ctor"),
        new("ModelRenderTexture",".ctor",true,"System.Void",["UnityEngine.GameObject","System.Int32","System.Int32","UnityEngine.Vector2","UnityEngine.Transform"],"CreateModelTextureSized","ctor"),
        new("g","get_timer",false,"TimerMgr",[],"GetTimer"), new("SceneBase","get_timer",true,"TimerMgr",[],"GetSceneTimer"),
        new("EGameType","OneOpenUIEnd",false,"System.String",["UIType/UITypeBase"],"OneOpenUIEnd"),
        new("EventsMgr","On",true,"System.Void",["System.String","Il2CppSystem.Action","System.Int32","System.Boolean"],"EventsOn"),
        new("EventsMgr","On",true,"System.Void",["System.String","Il2CppSystem.Action`1<ETypeData>","System.Int32","System.Boolean"],"EventsOnData"),
        new("EventsMgr","Off",true,"System.Boolean",["System.String","Il2CppSystem.Action"],"EventsOff"),
        new("EventsMgr","Off",true,"System.Boolean",["System.String","Il2CppSystem.Action`1<ETypeData>"],"EventsOffData"),
        new("EventsMgr","Off",true,"System.Boolean",["System.String"],"EventsOffAll"),
        new("EventsMgr","Emit",true,"System.Void",["System.String","ETypeData"],"EventsEmit"),
        new("UnityEngine.Video.VideoPlayer","Play",true,"System.Void",[],"VideoPlay"),
        new("UnityEngine.Video.VideoPlayer","set_playOnAwake",true,"System.Void",["System.Boolean"],"VideoSetPlayOnAwake"),
        new("UnityEngine.Video.VideoPlayer","set_isLooping",true,"System.Void",["System.Boolean"],"VideoSetIsLooping"),
        new("UnityEngine.Video.VideoPlayer","set_renderMode",true,"System.Void",["UnityEngine.Video.VideoRenderMode"],"VideoSetRenderMode"),
        new("UnityEngine.Video.VideoPlayer","set_targetTexture",true,"System.Void",["UnityEngine.RenderTexture"],"VideoSetTargetTexture"),
        new("UnityEngine.Video.VideoPlayer","get_targetTexture",true,"UnityEngine.RenderTexture",[],"VideoGetTargetTexture"),
        new("UnityEngine.Video.VideoPlayer","set_audioOutputMode",true,"System.Void",["UnityEngine.Video.VideoAudioOutputMode"],"VideoSetAudioOutputMode"),
        new("UnityEngine.Video.VideoPlayer","set_url",true,"System.Void",["System.String"],"VideoSetUrl"),
        new("UnityEngine.Video.VideoPlayer","SetDirectAudioVolume",true,"System.Void",["System.UInt16","System.Single"],"VideoSetDirectAudioVolume"),
        new("UnityEngine.Canvas","set_renderMode",true,"System.Void",["UnityEngine.RenderMode"],"CanvasSetRenderMode"),
        new("UnityEngine.AudioSource","set_playOnAwake",true,"System.Void",["System.Boolean"],"AudioSourceSetPlayOnAwake"),
        new("System.Reflection.Assembly","get_Location",true,"System.String",[],"SourceLocation"),
        new("MelonLoader.MelonLogger","Log",false,"System.Void",["System.String"],"Log") ];
    static bool ScopeAllowed(MethodReference m) => m.DeclaringType.FullName switch {
        "UnityEngine.Video.VideoPlayer" => Scope(m.DeclaringType) is "UnityEngine" or "UnityEngine.VideoModule",
        "UnityEngine.Canvas" => Scope(m.DeclaringType) is "UnityEngine" or "UnityEngine.UIModule",
        "UnityEngine.AudioSource" => Scope(m.DeclaringType) is "UnityEngine" or "UnityEngine.AudioModule",
        "System.Reflection.Assembly" => Scope(m.DeclaringType) is "System.Private.CoreLib" or "mscorlib" or "System.Runtime",
        "MelonLoader.MelonLogger" => Scope(m.DeclaringType) == "MelonLoader",
        _ => Scope(m.DeclaringType)=="Assembly-CSharp" };
    internal static List<Change> Apply(ModuleDefinition module, ModuleDefinition helper, Func<string,string,bool> validGetter)
    {
        var changes=new List<Change>();
        var helpers=All(helper.Types).SelectMany(t=>t.Methods).Where(m=>m.IsPublic&&m.IsStatic).ToArray();
        foreach(var caller in All(module.Types).SelectMany(t=>t.Methods).Where(m=>m.HasBody)) {
            foreach(var i in caller.Body.Instructions.ToArray()) {
                if(i.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Newobj) || i.Operand is not MethodReference original)continue;
                var m=original is GenericInstanceMethod gim?gim.ElementMethod:original;
                if(m.ExplicitThis||m.CallingConvention is not (MethodCallingConvention.Default or MethodCallingConvention.Generic)||m.DeclaringType is TypeSpecification||!ScopeAllowed(m))continue;
                var rule=Rules.FirstOrDefault(r=>r.Owner==m.DeclaringType.FullName&&r.Name==m.Name&&r.Instance==m.HasThis&&r.Return==Canon(m.ReturnType)&&r.Arity==m.GenericParameters.Count&&r.Parameters.SequenceEqual(m.Parameters.Select(p=>Canon(p.ParameterType))));
                bool getter=rule==null&&!m.HasThis&&m.GenericParameters.Count==0&&m.Parameters.Count==0&&m.ReturnType.FullName=="System.String"&&m.Name.StartsWith("get_",StringComparison.Ordinal)&&m.DeclaringType.FullName is "EGameType" or "EBattleType"&&validGetter(m.DeclaringType.FullName,m.Name);
                if(rule==null&&!getter)continue;
                if(rule?.Mode=="ctor" ? i.OpCode.Code!=Code.Newobj : i.OpCode.Code==Code.Newobj)continue;
                if(i.Previous?.OpCode.OpCodeType==OpCodeType.Prefix)continue;
                if(m.DeclaringType.FullName=="System.Reflection.Assembly" && m.Name=="get_Location" && m.HasThis==true && m.Parameters.Count==0 && m.ReturnType.FullName=="System.String") { }

                if(!m.HasThis&&i.OpCode.Code==Code.Callvirt)continue;
                var name=getter?(m.DeclaringType.Name=="EGameType"?"GetGameEventName":"GetBattleEventName"):rule!.Helper;
                string[] args=getter?["System.String"]:(rule!.Instance&&rule.Mode!="ctor"?[rule.Owner,..rule.Parameters]:rule.Parameters);
                var ret=rule?.Mode=="ctor"?rule.Owner:Canon(m.ReturnType);
                var target=helpers.SingleOrDefault(h=>h.Name==name&&h.GenericParameters.Count==(getter?0:rule!.Arity)&&Canon(h.ReturnType)==ret&&args.SequenceEqual(h.Parameters.Select(p=>Canon(p.ParameterType))));
                if(target==null)throw new InvalidOperationException("Missing exact helper for "+original.FullName);
                MethodReference imported=module.ImportReference(target);
                if(original is GenericInstanceMethod g) { if(g.GenericArguments.Count!=target.GenericParameters.Count)continue; var inst=new GenericInstanceMethod(imported); foreach(var a in g.GenericArguments)inst.GenericArguments.Add(module.ImportReference(a)); imported=inst; }
                else if(target.GenericParameters.Count>0)continue;
                var pop=m.Parameters.Count+(m.HasThis&&i.OpCode.Code!=Code.Newobj?1:0); var push=i.OpCode.Code==Code.Newobj||m.ReturnType.MetadataType!=MetadataType.Void?1:0;
                changes.Add(new(caller.FullName,caller.MetadataToken.ToString(),i.Offset,original.FullName,imported.FullName,pop,push,getter?"EventGetter":name));
                if(getter) { i.OpCode=OpCodes.Ldstr;i.Operand=m.Name[4..];caller.Body.GetILProcessor().InsertAfter(i,Instruction.Create(OpCodes.Call,imported)); }
                else { i.OpCode=OpCodes.Call;i.Operand=imported; }
            }
            // Inserted getter calls can move short branch destinations past sbyte range.
            foreach(var i in caller.Body.Instructions) if(i.OpCode.OperandType==OperandType.ShortInlineBrTarget) i.OpCode=i.OpCode.Code switch {
                Code.Br_S=>OpCodes.Br,Code.Brfalse_S=>OpCodes.Brfalse,Code.Brtrue_S=>OpCodes.Brtrue,Code.Beq_S=>OpCodes.Beq,Code.Bge_S=>OpCodes.Bge,Code.Bge_Un_S=>OpCodes.Bge_Un,Code.Bgt_S=>OpCodes.Bgt,Code.Bgt_Un_S=>OpCodes.Bgt_Un,Code.Ble_S=>OpCodes.Ble,Code.Ble_Un_S=>OpCodes.Ble_Un,Code.Blt_S=>OpCodes.Blt,Code.Blt_Un_S=>OpCodes.Blt_Un,Code.Bne_Un_S=>OpCodes.Bne_Un,Code.Leave_S=>OpCodes.Leave,_=>i.OpCode };
        }
        return changes;
    }
}
