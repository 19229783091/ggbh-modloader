# 兼容当前游戏版本（Unity 2020.3.49f1c1）的操作说明与原理

本文记录一次真实的“换游戏版本”适配：游戏更新到 2020.3.49f1c1 / 1.1.x 之后，
原来的 `tools/00-fetch-deps.sh → 01-dump-il2cpp.sh → 02-gen-interop.sh → 03-pack-runtime.sh`
流程在**第二步就走不通**，以及替代路线。

## 1. 为什么不能自己 dump / 生成 interop

新版游戏的 `global-metadata.dat` 做了字符串保护：

- 头部 magic 仍是 `0xFAB11BAF`，但 version 字段读出 `16`（2020.3 正常应为 27）；
- 整个 25 MB 文件里搜不到任何明文类型名（`mscorlib`、`UnityEngine`、`GameObject`、
  `Assembly-CSharp` 全部搜不到）；
- 偏移处出现 `mscWrli`、`dulM>` 这类变形字符串，结构像 v27 的
  `(length, offset)` 对，但字符串堆被加密/混淆。

Il2CppDumper 依赖明文类型名做映射，因此 **`01-dump-il2cpp.sh` 产不出可用输出，
`02-gen-interop.sh` 也就无从生成**。这不是流程参数问题，是版本层面的对抗。

## 2. 替代路线：复用游戏厂商预生成的互操作层

游戏侧有一个伴生宿主包 `com.guigugame.modhost`，其 APK 内
`assets/modbridge/runtime.zip`（约 27 MB，2026-11-19）就是整套底座：

- `dotnet/`（183 个文件）：Mono/运行时、0Harmony 2.13、Il2CppInterop.Runtime/Common/HarmonySupport 等；
- `interop/`（90 个程序集）：`Assembly-CSharp.dll`、`Il2Cppmscorlib.dll`、
  `UnityEngine.*Module`、`DOTween`、`GameConfPack2/3` 等——**与当前游戏版本严格匹配**；
- 另含 `BridgeRuntime.dll`、`UserModOrderSupport.dll`（游戏侧顺序支持）。

Loader 的 native profile 固定为 `2020.3.49`，与本版 `libunity.so` 里的
`2020.3.49f1c1 (9f87e50ef29c)` 一致，所以引擎层不需要改。

## 3. 新流程

```bash
# 1) 从宿主 APK 取出底座（可选 GAME_APK= 一并读 Unity 版本）
GAME_APK=$(pm path com.guigugame.guigubahuang | sed 's/package://') \
  bash tools/00a-extract-runtime.sh \
  "$(pm path com.guigugame.modhost | sed 's/package://')"

# 2) 打包底座（可直接传 runtime.zip）
RUNTIME_BASE=build/runtime-base/runtime.zip bash tools/03-pack-runtime.sh

# 3) 构建（需要 JDK17 + Android SDK + NDK；本机/Termux 环境不满足时走 CI）
bash tools/04-build.sh
```

`00-fetch-deps.sh` 仍需要（它取 Harmony 等构建期依赖）；`01`、`02` 在本版本下跳过。

## 4. 已一起修掉的两个坑

| 位置 | 问题 | 处理 |
| --- | --- | --- |
| `tools/02-gen-interop.sh:12` | 默认 `UNITY_VERSION=2020.3.9f1c1`，2020.3.9 会选错 Class27 分支，真机 SIGSEGV | 默认改为 `2020.3.49f1c1`，并加注释 |
| `tools/03-pack-runtime.sh` | 传游戏本体 APK 时 `unzip` 静默失败，后续报“找不到 runtime.zip” | 前置检查，缺 `assets/modbridge/runtime.zip` 时明确报错并 exit 3 |

## 5. 换版本后的检查清单

1. `libunity.so` 里的版本号是否仍是 `2020.3.49f1c1`；不是则要先评估 native profile；
2. 新 `runtime.zip` 的 `interop/` 是否仍含 loader 依赖的类型（`ModMgr`、`ModLoadData`、
   `GetLoadOrderData`、`SaveLoadOrderData`）——缺失即 API 漂移，需改 `runtime/Bridge/*.cs`；
3. `runtime/Compat/CompatRewriter.cs` 引用的游戏类型（`ConfRoleCreateFeature`、
   `ConfRoleDressEx`、`GetItem`、`AddUnit`、`GetHome`）是否仍存在；
4. 构建后在真机跑一次冒烟：启动游戏、导入一个 mod、激活、看日志；
5. 用 `ModDiagnostics.DumpLoadOrder` 输出的 `GetLoadOrderData().mods` 顺序，核对激活顺序。
