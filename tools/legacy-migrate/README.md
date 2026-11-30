# Legacy Unhollower → Il2CppInterop 1.5 metadata candidate

独立 Mono.Cecil 0.11.5 / .NET 8 CLI。只读输入程序集、Runtime 和依赖目录；唯一写入目录是显式 OUTDIR（以及 dotnet 自身的工具构建输出）。不执行目标程序集，不启动游戏，不加载 bridge，不生成 Interop。

```sh
/opt/dotnet/dotnet build LegacyMigrate.csproj -c Release
/opt/dotnet/dotnet bin/Release/net8.0/LegacyMigrate.dll \
  INPUT.dll /absolute/path/Il2CppInterop.Runtime.dll OUTDIR [dependency-directory ...]
```

本次远端复现：

```sh
/opt/dotnet/dotnet build ~/modloader/build-analysis/legacy-migrate/tool/LegacyMigrate.csproj -c Release
/opt/dotnet/dotnet ~/modloader/build-analysis/legacy-migrate/tool/bin/Release/net8.0/LegacyMigrate.dll \
  ~/modloader/build-analysis/Fatury.dll \
  ~/modloader/build-interop-work/runtime-android/Il2CppInterop.Runtime.dll \
  ~/modloader/build-analysis/legacy-migrate/derived \
  ~/modloader/build-analysis/legacy-migrate/runtime-zip
```

`runtime-zip` 是本次从 app/src/main/assets/modbridge/runtime.zip 提取的 DLL 元数据分析副本。此包中的 MelonLoader 为 0.6.5.1；不是 Fatury 编译时的 0.5.4。避免假设源码要求版本与此包一致。

输出 `Fatury.Interop15.dll` 保持程序集内部名称 Fatury，仅文件名区分。输出 `report.json` 给出原始/派生/Runtime SHA256、每个旧 TypeRef、旧 MemberRef、依赖身份、逐成员签名/候选/调用位置和 ClassInjector/AddComponent 调用。`report.txt` 为可搜索文本。

迁移按 TypeRef 的 Assembly scope 识别 UnhollowerBaseLib / UnhollowerRuntimeLib（ClassInjector 的 namespace 为 UnhollowerRuntimeLib，但本样本 scope 仍是 UnhollowerBaseLib）。目标类型必须实际存在于给定 Runtime；保留 metadata 名称中的泛型 arity，嵌套类型先递归映射 DeclaringType，再在目标父类内匹配子类型。Cecil TypeRef 表对象共享于 signatures、locals、instructions、TypeSpec、MethodSpec 和 attributes；修改共享 TypeRef 后序列化/回读验证残留，不使用字符串替换 DLL。类型实例的 generic arguments、数组 rank、byref/pointer/modifiers 和方法泛型参数由 Cecil 保留。

成员对比递归处理 generic TypeSpec 与 nested generic declaring type，按 !n/!!n 位置和实例实参归一化，检查返回值/参数/泛型数量/HasThis；向基类查找继承成员。检查只证明当前依赖目录中的名称和签名匹配，不证明程序集绑定、泛型约束、marshal、ABI、线程要求或原生 hook 正确。继承泛型的复杂多层替换、type forwarding 和平台 facade 绑定未建模，报告候选需人工核对。System/mscorlib/netstandard 不做成员缺口判定，仅列出 AssemblyRef 身份。

退出码 0：所有旧 TypeRef 已映射；3：仍有旧 TypeRef 或未映射类型；2：参数不足。**退出码 0 不代表所有成员依赖通过，更不代表可在 ARM64 执行。**

本次 6 TypeRefs、14 Unhollower MemberRefs 均匹配；外部总计 198 个名义成员匹配、30 个缺口。具体缺项和 ARM64 证据见同目录 ANALYSIS.md。该计数是加入窄原版规则之前的基线。后续新增 OriginalCompatRules：精确 MelonLoader/Harmony TypeRef→0Harmony/HarmonyLib，以及 UnityEngine.GameObject 的精确实例 get_active():Boolean→get_activeSelf()、set_active(Boolean):Void→SetActive(Boolean)；目标成员必须实际存在。setter为原版静态shim的等价简化。报告新增 AppliedOriginalRules（含源/目标/token/原版IL出处）；不自动增补游戏 bool 参数，不改 MelonLogger.Log→Msg。新Fatury验收为201匹配/26缺口，输入保持原hash；11项metadata正负例通过，详见 evidence/original-compat/managed-analysis.md。
