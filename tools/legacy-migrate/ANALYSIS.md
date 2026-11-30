# Fatury 派生副本分析结果

结论：旧 Unhollower 类型重定向在本样本上可做，已完成元数据层派生；直接运行 Fatury.ModMain.Init 仍有实质缺项，签名映射结果不构成 ARM64 注入兼容证明。

原始：/home/ubuntu/modloader/build-analysis/Fatury.dll

原始 SHA256：cc69d3cbe6a84a18ad89e36537ee893898e77284b1b9a92a8e81003840f2d117（迁移后再次读取校验保持）。

派生：/home/ubuntu/modloader/build-analysis/legacy-migrate/derived/Fatury.Interop15.dll

完整报告：/home/ubuntu/modloader/build-analysis/legacy-migrate/derived/report.json 和 report.txt。

Runtime：/home/ubuntu/modloader/build-interop-work/runtime-android/Il2CppInterop.Runtime.dll，AssemblyVersion 1.5.0.0。

## TypeRef 精确清单

全部原始 scope 均为 UnhollowerBaseLib, Version=0.4.18.0；本样本没有 scope=UnhollowerRuntimeLib 的 AssemblyRef，但含该 namespace 的 ClassInjector TypeRef。

| 旧 FullName | Runtime 1.5.0 FullName | Runtime 源码相对路径 |
|---|---|---|
| UnhollowerBaseLib.Il2CppReferenceArray`1 | Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray`1 | InteropTypes/Arrays/Il2CppReferenceArray.cs |
| UnhollowerBaseLib.Il2CppStringArray | Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray | InteropTypes/Arrays/Il2CppStringArray.cs |
| UnhollowerBaseLib.Il2CppArrayBase`1 | Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase`1 | InteropTypes/Arrays/Il2CppArrayBase.cs |
| UnhollowerBaseLib.Il2CppStructArray`1 | Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray`1 | InteropTypes/Arrays/Il2CppStructArray.cs |
| UnhollowerRuntimeLib.ClassInjector | Il2CppInterop.Runtime.Injection.ClassInjector | Injection/ClassInjector.cs |
| UnhollowerBaseLib.Il2CppObjectBase | Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase | InteropTypes/Il2CppObjectBase.cs |

上述 6 个 TypeRefs 中无 nested 类型；工具支持递归 nested owners。本样本含大量 closed generics 和 List<T>.Enumerator 等 nested generic 签名，写出/回读和归一化成员对比正常。保留原始方法体和泛型 instantiation，仅修改旧 TypeRef 的 scope/namespace/name。

14 个旧 MemberRefs（包括数组转换/GetEnumerator/get_Item/set_Item/get_Count/ctor，ObjectBase.Cast/TryCast，ClassInjector.RegisterTypeInIl2Cpp<T>）在 Runtime 1.5.0 上均名义匹配。输出 0 剩余旧 TypeRefs，0 UnmappedTypes。全部外部 MemberRef 共 228 个，198 匹配，30 缺口。

## 具体缺项（30 MemberRefs）

1. YamlDotNet 11.0.0.0 缺程序集，涉及 8 MemberRefs：DeserializerBuilder::.ctor、UnderscoredNamingConvention::Instance、BuilderSkeleton<T>::WithNamingConvention、DeserializerBuilder::Build、IDeserializer::Deserialize<T>(string)、YamlMemberAttribute::.ctor、Deserializer::.ctor、Deserializer::Deserialize<T>(string)。7 个 TypeRefs 缺依赖，完整列在 JSON。
2. 包内 MelonLoader 0.6.5.1，Fatury 要求 0.5.4.0：缺 Harmony.HarmonyPatch（3 个构造器：空参、Type/string、Type/string/Type[]）及 MelonLoader.MelonLogger.Log(string)。另有 HarmonyLib.HarmonyPatch 的使用；迁移工具没有把旧 Harmony 属性强制改名。
3. Assembly-CSharp 的 6 个签名变更：ResMgr.Load<T>(string) 当前为 Load<T>(string,bool)；ModelRenderTexture(GameObject,RawImage,Vector2) 当前增两个 bool；EGameType.OneOpenUIEnd(UITypeBase) 和 get_SaveData 返回 string 当前为 ulong；EventsMgr.On(string,Action,int,bool) 当前首参 ulong；g.get_timer() 返回 TimerMgr 当前为 ITimerMgr。增加可选参数也改变 CLR MemberRef，单改类型名称不足以修复。
4. UnityEngine.UIModule：Canvas.set_renderMode(RenderMode) 缺成员。
5. UnityEngine.CoreModule：GameObject.set_active(bool) 缺成员。
6. UnityEngine.VideoModule：VideoPlayer.Play、set_playOnAwake、set_isLooping、set_renderMode、set_targetTexture、get_targetTexture、set_audioOutputMode、set_url、SetDirectAudioVolume，共 9 个成员缺项。
7. UnityEngine.AudioModule：AudioSource.set_playOnAwake(bool) 缺成员。

这些是当前 runtime.zip 依赖副本中的实际 metadata 缺项；其中 Unity 方法可能与移动端 stripped metadata/生成可见性相关，报告不把所有缺项都归因于游戏版本。未重跑任何 Interop 生成。

其他身份差异：0Harmony 请求 2.9.0.0，包内 2.3.3.0；Newtonsoft.Json 请求 12.0.0.0，包内 13.0.0.0。CLR 最终如何绑定仍需宿主实测。

## ClassInjector / ARM64 的证据链

源码根：/home/ubuntu/modloader/build-interop-work/Il2CppInterop-1.5.0。

- 派生 Fatury.ModMain.Init 从 IL_0005、000a、000f、0014、0019 连续调用 RegisterTypeInIl2Cpp<VideoScript/ArtifactSpriteScript/ItemFloatScript/PortraitDynamicScript/WholePortraitScript>。实际入口并非只读配置；JIT/解析也可能更早遇到其余缺项。
- Runtime Injection/ClassInjector.cs:196 调用 InjectorHelpers.Setup()。
- Injection/InjectorHelpers.cs:72–81，Setup 首先 ApplyHook(GenericMethod_GetMethod_Hook)，随后多个元数据/类型查找/GC hooks。
- Injection/Hooks/GenericMethod_GetMethod_Hook.cs:43–50 仅有 x64 signature；:64–70 fallback 对 il2cpp_object_get_virtual_method 使用 XrefScannerLowLevel.JumpTargets(...).Single()。
- Injection/Hooks/Class_FromName_Hook.cs:34–39 和 Class_FromIl2CppType_Hook.cs:39–44 同样对 native export 调用 JumpTargets(...).Single()。
- Il2CppInterop.Common/XrefScans/XrefScannerLowLevel.cs:1 使用 Iced.Intel；XrefScanner.cs:51–58 Decoder.Create(IntPtr.Size * 8, codeReader)。ARM64 的 IntPtr.Size=8 在这里选择的是 Iced x86-64 decoder，不是 AArch64 decoder。
- Injection/Hook.cs:26–43 对 FindTargetMethod() 的结果继续 Detour.Apply。即使 PInvoke 已成功，这些寻找 native 内部函数和 detour 路径仍是独立要求。

不仅检查源码：使用现有 Cecil inspect 对给定 runtime-android DLL 和 runtime.zip/Common DLL 导出 IL，证实部署候选的 InjectorHelpers.Setup 仍有多个 Hook.ApplyHook 调用；Common AssemblyRef 含 Iced 1.17.0.0，并有 decoder 调用。证据文件位于远端 /home/ubuntu/modloader/build-analysis/legacy-migrate/evidence/{runtime-injectorhelpers.il.txt,runtime-classinjector.il.txt,common-xrefscanner.il.txt,fatury-modmain.il.txt}。

这是静态实现不适配 ARM64 指令扫描的具体证据，不是已观测真机异常堆栈；本子任务没有执行设备或目标代码。尚未证明的部分包括 ARM64 native 内部地址定位、detour provider、IL2CPP-to-managed trampolines、generic injection、Harmony native patching。主线 BridgeProbe.Init 与 g.mod 读取成功没有覆盖这些路径。

## 父代理试跑入口

此副本可用于独立 metadata/绑定探测或隔离载入诊断。保留程序集名称 Fatury，因此不要在同一个 AssemblyLoadContext 同时加载原版与派生版。若后续在设备试跑，首先记录 Assembly.Load/类型枚举/依赖解析结果，再把首次 ClassInjector.RegisterTypeInIl2Cpp<T> 作为独立探针记录异常链和 native hook 日志；不要把现有全量 Fatury.ModMain.Init 的失败简单归为 TypeRef 迁移失败。

本次没有修改 runtime/Bridge cpp、已有工具、runtime.zip、游戏/Interop 程序集原文件；只在本地新增 modloader/tools/legacy-migrate 和远端新增 build-analysis/legacy-migrate。没有操作设备。
