# GGBH ModLoader

鬼谷八荒 Android 端的自研 Mod 启动器。在自己的宿主进程里复用游戏引擎（Unity + IL2CPP），
通过 Mono/.NET 8 + Il2CppInterop 运行 PC 导出的代码 Mod（`ModCode/dll`）与资源 Mod
（`ModAssets`），并提供管理器界面导入、启停和查看日志。

> 本项目只包含加载器自身源码。**不包含**游戏本体、游戏资源、原版管理器二进制或任何
> 用户 Mod 内容；构建时需要你自备这些文件。

## 特性

- 双进程：`:modmanager` 负责导入/启停/日志，`:game` 承载 UnityPlayer 与游戏引擎。
- 复用已安装游戏的 dex / so / assets，构造前注入游戏 `resources.arsc` 与 `res/`。
- hostfxr 三阶段启动托管运行时（Mono 底座），进入前安装线程协作所需的 mono hook。
- IL2CPP 互操作：ARM64 自适配 `Il2CppInterop`，native profile 固定 **2020.3.49**
  （`2020.3.9` 会选错 Class27 分支并导致 SIGSEGV）。
- Harmony 补丁：公开 Harmony 2.13 + MonoMod 底座，`Il2CppInterop.HarmonySupport` 注册后
  支持 IL2CPP 方法 patch。
- 兼容重写器：把旧 Unhollower 引用、`GameObject.active`、`MelonLoader.Harmony` 命名空间、
  `ModMgr.GetLoadOrderData`、Fatury 路径/模板/Transform 查找等重写到 Android 可用实现。
  CLI 与运行时共用同一个 `CompatRewriter.Rewrite` 入口。
- 运行时会把代码 Mod 重写为独立副本，原件哈希不变，派生文件带 manifest。
- **Mod 体检（只读）**：静态分析构成、程序集、资源包与加密资源，给出兼容风险报告，
  不改 mod、不激活；报告落盘 `inspect.json`。见 `docs/INSPECT-AND-ORDER.md`。
- **加载顺序**：可手动钉住/上移下移，也可「自动排序」——依赖拓扑排序 + 框架/补丁/
  数据表/资源分层 + 同资源覆盖者靠后；支持 Mod 自带 `mod.order.json` 声明依赖。
- **放宽导入**：没有 `ModExportData.cache` 的包也收，标「非标准包」，可体检但不许激活。

## 目录

```
app/src/main/java/com/ggbh/loader/   管理器、宿主 Activity、仓库、日志
app/src/main/cpp/                    il2cpp hook、Dobby detour、hostfxr 启动、信号链
runtime/Bridge/                      托管入口、Interop 启动、Mod 加载
runtime/Compat/                      兼容重写器与 Android API 适配
runtime/CompatProbes/                真机探针（register/component/delegate/harmony）
app/src/main/java/com/ggbh/loader/analysis/  Mod 体检与排序（纯 Java，无第三方依赖）
tools/                               构建、打包、资源注入、CLI（00a 取运行时，00~04 主流程）
docs/INSPECT-AND-ORDER.md            体检与排序的规则、限制和 mod.order.json 格式
docs/COMPAT-2020.3.49.md             最新版游戏的兼容结论与换版本检查清单
third_party/interop-android/         ARM64 适配补丁与构建工具
docs/README-history.md               旧版开发记录（含历史状态，仅作参考）
```

## 构建前置

| 依赖 | 版本/说明 |
|---|---|
| JDK | 17 |
| Android SDK | build-tools 34.0.0，platform 34 |
| NDK | 26.x |
| Gradle | 8.7 |
| .NET SDK | 8.0.x |
| 游戏 APK | 需与目标版本匹配，提供 `assets/modbridge/runtime.zip` 与 `resources.arsc`/`res/` |
| 签名口令 | 通过环境变量 `GGBH_KS_PASS` 传入，仓库不保存 |

`runtime.zip` 是游戏自带的托管运行时底座（含 `dotnet/` 与 `interop/` 代理）。
它**不入库**，请从你自己的游戏安装包提取，或用 `RUNTIME_BASE=<apk或zip>` 指定。

## 构建

```bash
export GGBH_KS_PASS='<你的签名库口令>'
export RUNTIME_BASE=/path/to/runtime.zip        # 或游戏 APK
export GAMERES=/path/to/gameres                 # 含 resources.arsc 与 res/
export HARMONY_RUNTIME_DIR=/path/to/harmony     # 完整 0Harmony + MonoMod 运行时
bash tools/04-build.sh
```

`HARMONY_RUNTIME_DIR` 不能省略，否则打包会退回到 NuGet 的精简 `0Harmony`，
启动时报 `TypeLoadException: HarmonyLib.Public.Patching.PatchManager`。

只改托管层时：

```bash
(cd runtime/Bridge && dotnet build -c Release)
(cd runtime/Compat && dotnet build -c Release)
cp runtime/Compat/bin/Release/net8.0/BridgeCompat.dll runtime/BridgeCompat.dll
```

`03-pack-runtime.sh` 只从 `runtime/BridgeCompat.dll` 取 helper，不读 `bin/`。

## 运行与日志

安装签名后的 APK，启动 `com.ggbh.loader/.HostActivity`。日志位于：

```
/storage/emulated/0/Android/data/com.ggbh.loader/files/
  ModExportData/ModBridge/runtime.log     托管运行时与 Mod 初始化
  ModExportData/clr-host.log              hostfxr 三阶段
  ModExportData/boot-probe.txt            启动探针
  hook.log                                native hook（追加写）
  logs/ggbh-*.log                         Java 侧
```

## 兼容重写（CLI）

```bash
dotnet tools/compat-rewrite/bin/Release/net8.0/CompatRewrite.dll \
  input.dll BridgeCompat.dll out.dll interopDir [dependency-dir ...]
```

输出会生成 `*.manifest.json`，记录原件哈希、派生 MVID、规则命中与成员缺口。
原件不会被修改。

## 已知限制

- 仅验证 arm64-v8a、Unity 2020.3.x + IL2CPP；其他 ABI/Unity 版本未验证。
- 资源包转换（PC AssetBundle → Android）与导入期准备流程尚未完整移植；
- 体检与排序是静态层：管理器里的顺序不等于游戏侧 `GetLoadOrderData()` 的顺序，
  需用 `ModDiagnostics.DumpLoadOrder` 核对；
  依赖 `.ab` 的 Mod 可能无法直接使用。
- 泛型/结构体/HFA/ref-out 等复杂 Interop 场景未系统验证。
- 视频、音频、复杂 UI 资源替换需按实际 Mod 逐项验证。

## 许可与第三方

本仓库源代码的许可证由仓库所有者选择（见 `PUBLISH.md`）。
运行时依赖各自的许可证：Il2CppInterop（MIT）、Harmony/MonoMod（MIT）、
Dobby（Apache-2.0）、And64InlineHook（MIT）、.NET Runtime（MIT）。
分发二进制构建产物时请附带对应许可证与版权声明。

## 免责声明

本项目用于个人学习与 Mod 兼容性研究。使用前请自行确认你拥有游戏与 Mod 的合法使用授权，
不要分发游戏本体、游戏资源或付费内容。
