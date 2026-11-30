# Il2CppInterop 1.5.0 ARM64 minimal source adaptation

独立远端源码：`txy:/home/ubuntu/modloader/build-interop-arm64`。基线是 `build-interop-work/Il2CppInterop-1.5.0`，保留已有 Android `libil2cpp.so` P/Invoke 改动。没有以原版私有 Runtime/Bridge DLL 作为本次实现或构建输入；原版 IL 只作为行为证据。

## 补丁

- `arm64-minimal.patch`：相对已做 Android P/Invoke 的本地基线，仅本次 8 个源码文件。
- `full-from-upstream-1.5.0.patch`：相对 `source-v1.5.0.tar.gz` 上游全部源码差异，包含原有 P/Invoke 更名。
- `source/`：8 个变更源码最终副本；`source-manifest.json` 记录基线/结果哈希。
- `tools/Probe.cs`：通过 reflection 调用实际编译 Common 的私有 ARM64 scanner，host 上做 synthetic 指令和现有 ELF 静态定位链验证，不执行 ARM64 native 代码。
- `tools/build-arm64.sh`：SDK `/opt/dotnet`，串行 MSBuild，三个程序集的项目依赖链一次构建；无 Gradle 和 Interop generator。

上游包 SHA256：`794706fb33b20c1c2d75d7ae8ad82d03f507e9e324231da302d4ec1402365cd5`。独立副本现有 `global.json` 已为 SDK 8.0.0 + latestFeature，实际选择 8.0.428，因此无需改动。

## 最小行为

1. Common `JumpTargets` 保留原双参数方法，新增三参数 instruction budget overload。ARM64 默认 250 条、每条 4 字节；接受直接 B/BL，imm26 符号扩展，RET 时按 ignoreRetn 停止；不在 B 处提前退出，严格保持原版 ARM64 instruction-order 枚举。条件分支与 BR/BLR 不求值（无寄存器状态）；x86 原 Iced 路径保留。
2. FromType 取 export 跳转 First；FromName 取 export First 后仅扫 1 条，可选二级跳板。GetFieldDefaultValue 走 export First → Last → 3条取Last/其它取First，MonoField 回退保持原版 First → First → Last → ElementAt(2)。
3. GenericMethod ARM64 走 export First，再按 HasShim/Unity2020/ignoreRetn 和 Take(2).Last 的原 IL 条件定位，失败在有 shim 时重试忽略 shim；x86 原逻辑保留。
4. ARM64 ClassInit 直接绑定 **libil2cpp 句柄**中的 `il2cpp_class_has_references`，返回值由 void delegate 丢弃，不扫 x86 字节，不使用 coreclr MonoClass helpers。
5. ARM64 finalizer locator 明确返回零；`Il2CppObjectPool.DisableCaching` 静态初值按 Arm64 为 true，确保首次普通 wrapper 前关闭 weak cache。injected class 的 managed identity 恢复分支保持在缓存开关之前。桌面缓存默认不变。
6. ARM64 Setup 显式跳过 metadata-index ApplyHook，并写 `ARM64 metadata index hook disabled (not adapted)`。类型保留作未来适配；没有宣称该功能已实现。
7. `Il2CppModule` 改为按需属性，避免 ARM64 不走签名扫描时仍提前依赖 Android Process.Modules。导出解析仍经 NativeLibrary；错误信息不再强取 ProcessModule。

## 构建与交付

实际 DLL 在远端 `artifacts/Il2CppInterop.Common.dll`、`artifacts/Il2CppInterop.Runtime.dll`、`artifacts/Il2CppInterop.HarmonySupport.dll`。`bin/` 中随基线复制的旧 DLL 不属于本次交付。HarmonySupport 无额外源码修改，属于备用构建；实际使用的主目标是 ClassInjector 与 managed delegate 的标量签名。

本次范围没有实现 ARM64 full xref/global metadata initialization、ADRP+ADD+BR 求值、结构体/HFA/HVA/sret ABI 或普通 managed Harmony 后端。Runtime/DelegateSupport 的现有 scalar thunk 交主线通过 Bridge/device smoke probe 实测；宿主静态定位成功与设备 detour/注入成功分开记录。
