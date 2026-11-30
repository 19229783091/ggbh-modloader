# GGBH ModLoader（Android 宿主 + Mono/.NET 8 + Il2CppInterop）

## 当前状态（2026-11-15 17:13，优先于下文）

用户已确认当前版本 TapTap 转圈与 Fatury 字体显示恢复正常，截图可见 Fatury 介绍窗、立绘与中文说明。稳定版 APK 为 `dist/ggbh-taptap-fatury-candidate.apk`，SHA256 `6477a9808c8c58da0b20a1b9061d866feefafe74a81d75baadbe34b4b8e30892`；源码与构建身份备份在 `backups/stable-20261115-1713/`。

本轮完成：TapTap 计费 Intent 键值修正、Fragment 启动入口补齐、移除吞请求/伪造取消、生命周期对齐原版；Fatury 的 GetHome/GetFaturyHome、路径分隔符、`Resources.Load<T>` 模板、真实 Mod 加载顺序重写，以及 Android 资源前后处理桥。新版 Fatury 原件离线重写：成员缺口 0、helper 缺口 0、结构检查通过。

仍待逐项验证：立绘/音频/UI 的实际替换效果、`ModAssetBundles`/`BundleConversion`/导入期资源准备、管理器启停与配置字段回归、设备侧重装与日志复核。不要以静态通过或用户侧单一画面替代逐功能验证。

以下“暂停状态”段落与历史阶段记录保留为背景，其中未完成编辑的警告已在本次构建前修复；最新事实仍以 `../HANDOFF.md` 为准。

## 2026-11-15 12:30 更新（历史阶段记录）

启动卡点已修复；真机进入主菜单。根因为 `<Init>b__0` 替换后丢失原 trampoline，吞掉其捕获的 Action，恢复透传后游戏自然调用 ConfMgr.Init。ConfMgr/ModMgr 的相关方法为实例方法，不应以 null this 调用。

当前链路：原配置回调透传 → 游戏初始化 ConfMgr → 在同一引擎线程取 `g.mod` 实例并执行 LoadAllMod → 项目数 1 → g.Update pump 执行托管 ModMain.Init。验证探针通过互操作读取 g.mod.loadedModCount=1，写出 tid=23656，与 UnityMain 一致。

Interop 不负责切换线程。hostfxr 入口 Bootstrap 在独立 pthread 执行；Unity API 留在 g.Update pump。桥接、代理与 Mod DLL 必须共用 BridgeRuntime 的 AssemblyLoadContext，否则出现两份运行时单例。

打包默认采用自研 native/dex，不注入原版 classes3.dex/bridge.so；03 脚本使用 third_party/interop-android 的 Android Runtime DLL，04 每次编译后重打 runtime.zip 并 zipalign/签名。

当前边界：基础项目扫描和独立代码探针已通过；现有 Fatury.dll 缺旧 UnhollowerBaseLib，完整功能待迁移验证。自生成代理因 txy 内存不足 exit=1，发布 0 个；当前包仍复用底座里的 interop 代理。ClassInjector、managed delegate、Harmony ARM64 后端尚待实测。完整证据与后续步骤见 ../HANDOFF.md。

以下内容保留为历史排障记录，涉及“Interop自动解决线程”“全部Mod成功”或旧路径的描述以本节和 HANDOFF 最新记录为准。

目标：以原版 `com.guigugame.guigubahuang` 为引擎，在自己的宿主进程里加载 PC 端导出的
Mod（`ModExportData.cache` / `ModExcel/*.json` / `ModAssets/*` / `ModCode/dll/*.dll`）。

## 架构

```
:modmanager   ManagerActivity ── 导入/启停/原子激活/诊断（纯 Java，不进引擎）
:game         HostApplication
                ├─ GameClassLoader(宿主dex + 原游戏dex)，替换 ActivityThread.mPackageInfo.mClassLoader
                ├─ SigCheck（原包证书 SHA-256 白名单 + 引擎 so 存在性）
                └─ HostActivity
                     ├─ addAssetPath(原游戏APK) → Unity 读到 assets/bin/Data
                     ├─ NativeBridge.preload → dlopen libmain/libunity/libil2cpp (RTLD_GLOBAL)
                     ├─ RuntimeInstaller → files/modbridge/runtime（原子升级）
                     ├─ NativeBridge.bootstrap → hostfxr → BridgeRuntime.dll（CoreCLR 起来，等 domain）
                     └─ 反射 new UnityPlayer(this) → Unity 初始化 → il2cpp domain 就绪
                                                          ↓
                              Bridge.Entry.Boot → 轮询 engineReady
                                 → Il2CppBoot.Start()（interop/*.dll）
                                 → ModLoader.LoadAll()（Harmony.PatchAll）
                                 → Status.Write(ModBridge/runtime.json)
```

## 目录

| 路径 | 内容 |
|---|---|
| `app/src/main/java/com/ggbh/loader/` | 宿主 Java 层（9 个类，无第三方依赖） |
| `app/src/main/cpp/` | `libggbhbridge.so`：il2cpp 定位/导出表、hostfxr、信号链、Dobby 门面 |
| `runtime/Bridge/` | 托管宿主（net8.0），编译成 `BridgeRuntime.dll` |
| `tools/` | 01 dump il2cpp → 02 生成 interop → 03 组装 runtime.zip → 04 构建 |
| `app/src/main/assets/modbridge/` | 构建产物 runtime.zip / runtime.payload（不在仓库里） |

## 构建（Linux + JDK17 + NDK26 + .NET8）

```bash
# 0) 依赖
export ANDROID_HOME=/opt/android-sdk JAVA_HOME=/usr/lib/jvm/java-17-openjdk-amd64
sdkmanager "platforms;android-34" "build-tools;34.0.0" "ndk;26.3.11579264" "cmake;3.22.1"

# 1) 托管宿主
cd runtime/Bridge && dotnet build -c Release

# 2) 运行时包：用原包 runtime.zip 当底座，只换 BridgeRuntime.dll
cd ../.. && tools/03-pack-runtime.sh /path/to/guigubahuang.apk

# 3) Dobby + APK
tools/04-build.sh
```

游戏版本变化时重跑：

```bash
tools/01-dump-il2cpp.sh /path/to/guigubahuang.apk
tools/02-gen-interop.sh build/il2cpp/dump/DummyDll
INTEROP_DIR=$PWD/build/interop tools/03-pack-runtime.sh /path/to/guigubahuang.apk
```

## 多渠道兼容（默认签名校验已关闭）

`SigCheck` 现在是"引擎定位器"，按优先级找目标客户端：

| 顺序 | 规则 | 覆盖场景 |
|---|---|---|
| 1 | 精确 `com.guigugame.guigubahuang` | 官方 / TapTap 包 |
| 2 | 前缀 `com.guigugame.guigubahuang.*` | 各渠道后缀包（如 `.bilibili` / `.huawei` / `.mi`），多包命中取 versionCode 最大 |
| 3 | 引擎特征扫描：`nativeLibraryDir` 里有 `libil2cpp.so`+`libunity.so`，且应用名含"鬼谷"/"guigu" 或包名含 `guigubahuang` | 被改名换壳的分发包 |

签名校验由 `SigCheck.STRICT_CERT_SHA256` 控制：**默认空数组 = 不校验**。
每次启动都会把检测结果打到 logcat（tag `GGBHLoader`）：

```
engine found by=channel-suffix pkg=com.guigugame.guigubahuang.xxx ver=1.2.3
           apk=/data/app/.../base.apk abi=/data/app/.../lib/arm64 cert=<sha256>
signature check: disabled (multi-channel)
```

想锁定时把日志里那串 `cert=` 抄进 `STRICT_CERT_SHA256` 即可，不用改别处。

> 多渠道的一个真实限制：`runtime.zip` 里的 `interop/` 是按**某一版** `libil2cpp`
> 生成的代理程序集。不同渠道包如果引擎版本不同，得按那版重跑 `01/02` 脚本。
> 宿主侧（dex 复用、UnityPlayer 反射、CLR 启动）与版本无关，不用改。

## 仍需要按环境适配的两处

1. **`DobbyDetourProvider`** —— Il2CppInterop 的 `IDetourProvider` 签名随版本变；
   底层 `Native.Hook` 不用动，只改接口适配。
2. **`Il2CppBoot.Start()`** —— `Il2CppInteropRuntime.Create(...)` 是 1.5.x 形状；
   旧版走 `Il2CppInteropManager` / `ClassInjector`。

## 已知边界

- 仅 arm64-v8a；targetSdk 27（hidden-API 宽松 + CLR JIT 需要匿名可执行页）。
- 不碰账号/支付：宿主不做登录绕过，billing 也只在需要时转发给原渠道。
- 代码 Mod 属实验能力：加载失败只写日志，不影响游戏本体。

## 构建状态（2026-11 实测）

在 Ubuntu x86_64 + JDK17 + NDK 26.3 + .NET SDK 8.0.428 + Gradle 8.7 上完整通过：

| 产物 | 结果 |
|---|---|
| `BridgeRuntime.dll` | 18 KB，net8.0，Harmony 2.3.3 + Il2CppInterop.Runtime 1.5.0 |
| `libggbhbridge.so` | arm64-v8a，导出 8 个符号（3 个 JNI + `ggbh_mod_hook/unhook` + `ggbh_il2cpp_attach` + `ggbh_read_mod_path`） |
| `assets/modbridge/runtime.zip` | 25 MB（原包 dotnet/ 与 interop/ 复用，替换宿主 DLL） |
| `ggbh-modloader-signed.apk` | 26 MB，targetSdk 27，minSdk 23，仅 arm64-v8a |

踩过的坑（脚本里已固化修法）：

1. **Dobby master 编不过**：`closure_bridge_arm64.asm` 用了 Mach-O 的 `@PAGE/@PAGEOFF`，
   新版 clang 报 `invalid symbol kind for ADRP relocation`；且 `os_arch_features.h` 引用了
   未声明的 `OSMemory`。→ 默认改用 **And64InlineHook**（单文件、`extern "C"`、有 origin），
   Dobby 作为可选后端并附带 asm 补丁。
2. **Il2CppInterop 1.5 的接口位置**：`IDetour/IDetourProvider` 在
   `Il2CppInterop.Runtime.Injection`，`RuntimeConfiguration/Il2CppInteropRuntime` 在
   `Il2CppInterop.Runtime.Startup`，且 `UnityVersion` 是 `System.Version` 而不是字符串。
3. **`-fvisibility=hidden` 会吞掉非 JNI 导出**：`ggbh_mod_hook` 等必须显式
   `__attribute__((visibility("default")))`，否则 version-script 也救不回来。
4. **manifest 不能照抄二进制枚举值**：`screenOrientation="6"` → `sensorLandscape`，
   `configChanges="0x40001fff"` → 枚举名逐项展开。
5. **lint 会因 targetSdk 27 直接 fail**：`lint { checkReleaseBuilds = false }`，这是我们
   刻意保留 targetSdk 的场景，不是疏漏。


## 真机验证记录（2026-11-15，OnePlus / Android 16）

### 现状

**引擎已跑通**：`:game` 进程内成功反射构造 `com.unity3d.player.UnityPlayer`，
`libil2cpp.so` 映射 7 段、RSS 约 850 MB、无异常退出。

```
I/GGBHLoader: process=com.ggbh.loader:game hostLib=/data/app/.../lib/arm64 gameProcess=true
I/GGBHLoader: shared game loader installed: /data/app/.../com.guigugame.guigubahuang-.../base.apk
I/GGBHLoader: preload rc=0
I/GGBHLoader: engine resources ready: pkg=com.guigugame.guigubahuang
I/GGBHLoader: unity player started
```

托管运行时（`managed.on` 开关）**默认关闭**，原因是下面第 4 条还没解决。

### 排障过程中修掉的真问题

1. **`hostfxr_initialize_parameters` 漏了 `size` 字段** → hostfxr 把指针当 size，
   按错位偏移解引用，SIGSEGV 在 `/data/us…` 上。这是硬 ABI 错误。
2. **`getResources()` 没换成游戏包的** → `UnityPlayer` 构造时
   `GetGJViewContentDescription()` 调 `getString(R.string.xxx)` 拿到 ID `0x0`，
   抛 `Resources$NotFoundException`，表现就是"启动失败"。
   修法：`getPackageManager().getResourcesForApplication(gameInfo)` 并覆写 `getResources()`。
3. **不能改宿主自己的 `ApplicationInfo.nativeLibraryDir`** → 之后
   `System.loadLibrary("ggbhbridge")` 会跑去游戏目录找 so。改成记下原始路径、
   用绝对路径 `System.load()`。
4. **`runtime.zip` 里的 `libcoreclr.so` 不是 CoreCLR，是 MelonLoader 定制版 Mono**
   （1314 个 `mono_*` 导出 + `mono_melonloader_set_thread_checker`）。
   进入托管时 Mono 会 `g_error("Threads explicit registering is not previously enabled")`
   并 `exit(255)`。已确认：
   - 与调用线程无关（JNI 线程 / 自建 pthread 都一样）
   - `mono_jit_init_version` + `mono_threads_attach_coop` 都不解决
   - `mono_melonloader_set_thread_checker(fn)` 装了也不解决
   - 原版是同一条路线（hostfxr + libcoreclr）却成功，差异仍在定位中
   所以托管层做成开关文件 `<外部files>/managed.on`，存在才启动，避免拖死游戏。

### 日志

三条线统一到 `<外部files>/logs/ggbh-<时间戳>.log`，
管理器里有「查看日志 / 复制日志」，失败页也会提示日志目录。
另外 native 的 `clr-host.log`、托管的 `ModBridge/runtime.log` 会一起被 dump 出来。

## 关键一步：注入原游戏资源表

TapSDK 的 `TapTapActivity` / `TapLoginHelperActivity` 代码在游戏 dex 里，它们用到的
`layout` / `drawable` / `string` 资源 ID（如 `0x7f080009`）只存在于**原游戏的 resources.arsc**。
宿主 APK 自己的 arsc 里没有这些 ID，Activity 一启动就：

```
Unable to start activity ComponentInfo{com.ggbh.loader/com.taptap.sdk.ui.TapTapActivity}:
  android.content.res.Resources$NotFoundException: Unable to find resource ID #0x7f080009
```

`addAssetPath(游戏APK)` 救不了 —— 两个 arsc 的 package id 都是 `0x7f`，AssetManager
合并时同名 package 只认第一个，游戏表被丢掉。

唯一可靠做法（也是原版启动器的做法）是把游戏资源**真正放进宿主 APK**：

```bash
# 从原游戏 APK 里取资源（res 只有 0.7 MB，其余都在 assets/bundle 里）
unzip game.apk 'resources.arsc' 'res/*' -d gameres
# 编译后注入
tools/06-inject-game-res.sh app-release-unsigned.apk gameres
```

注入后 `aapt2 dump resources` 能看到 74 个 layout，TapTap 组件正常拉起。
`tools/04-build.sh` 已经内置这一步（依赖 `third_party/gameres/`）。

## Mod 加载：接管 pathModExportData（自研，不依赖原版 so）

### 结论先行：游戏自己就带完整 Mod 系统

用 `il2cpp_class_get_methods` 枚举出来（真机 02:21 实测）：

```
ModMgr:
  get_pathModExportData/0   get_loadedModCount/0   get_isModCache/0
  Init/1   Destroy/0   LoadAllMod/0   LoadMod/1   TestModNew/2
  GetModProjectData/1   GetModPathRoot/1   IsLoadMod/1
  LoadSpriteBigTex/1   LoadSprite/2   LoadWav/1   LoadAB/1(0x0)
  UnloadUnusedAssets/0   InitCacheCheck/2   SubscripAllMOD/1
  IntoCache/0   GetLoadOrderData/0   SaveLoadOrderData/1
  ExcelImportConf/1   ExcelImportConf/2   DeleteDLLFile/0

ModImportTool:
  LoadModExportDataToConf/2   LoadModExportData/1   LoadTableItemCheck/3
  LoadTableItem/2   ImportJson/2   GetItemInKey/2
```

所以要做的不是"实现 Mod 系统"，而是**把 `pathModExportData` 换成我们的目录**，
剩下的 `Init → LoadAllMod → LoadTableItem → ImportJson` 游戏自己会走。

### 踩过的坑（都是真机 tombstone 换来的）

1. **不能在自建线程上写静态字段**
   `field_static_set_value(ModMgr.pathModExportData, ...)` 之后 0.6 秒，
   `UnityMain` 抛 FATAL、我们的线程在 `libil2cpp.so+0x1618b70` abort（tombstone #04 是我们的 so）。
   结论：il2cpp 的字段写要在引擎线程做。
2. **提前 `dlopen(libil2cpp.so)` 会让 il2cpp 在 Unity 初始化前跑起来**，
   内部 assert 直接 abort（tombstone #01 在 libil2cpp 里）。
   只能 `RTLD_NOLOAD` 探测，绝不主动加载。
3. **hook `il2cpp_init` 会挡住引擎初始化**（装完 hook 后 Unity 一条日志都没有，
   SurfaceFlinger 也没有 surface）。
4. **`ggbh::attach()` 之前必须先把 api 表 resolve 出来** —— `preload` 只 dlopen 不 dlsym，
   attach 直接返回 null（表现为 `installPathHook rc=-1`）。

### 现在的做法

hook `ModMgr.get_pathModExportData()` 这个 **getter**，让它永远返回我们的目录：

```cpp
Il2CppString* my_getPathModExportData() {
    if (!g_modRootString) g_modRootString = api.string_new(g_modRoot);
    return g_modRootString;
}
```

- 不写字段 → 不碰 il2cpp 内部状态 → 不崩
- getter 在引擎线程被调用 → 天然安全
- 任何时刻读都拿到我们的路径，游戏自己的 `Init/LoadAllMod` 就会去扫

真机验证：

```
I/GGBHLoader: preload rc=0
I/GGBHLoader: unity player started
I/GGBHLoader: installPathHook rc=0 root=/storage/emulated/0/Android/data/com.ggbh.loader/files/mods
```

### Mod 放哪

```
/storage/emulated/0/Android/data/com.ggbh.loader/files/mods/
    ModExportData.cache
    ModCode/dll/MOD_xxx.dll
```

（就是 PC 版 Mod 的目录结构，游戏自己解析）


## 照原版实现的 Mod 支持（反汇编 libggbhbridge.so 得到的规格）

原版 so（stripped，只有 8 个业务符号）反汇编结论：

| 事实 | 证据 |
|---|---|
| `pathModExportData` 是 **hook getter**，不是写字段 | 它根本没导入 `il2cpp_field_static_set_value`；`0x4f4dc` 取 `"get_pathModExportData"`、`w2=0`，替换体 `0x51fa4` 拼 `root+"/ModExportData"` 后 `il2cpp_string_new` 返回 |
| 钩子全部由 **`il2cpp_runtime_invoke` 的第一次调用**触发安装 | `0x4e890` 取 `il2cpp_runtime_invoke`，`DobbyHook` → 替换体 `0x4eafc`，带 latch `0xadb18`，首次进入装完 10 个钩子再透传 `(mi,obj,args,exc)` |
| 装钩子前没有 `il2cpp_init` 钩子、没有 domain 轮询 | `nativeBootstrap` 只 `pthread_create(0x4e118)`，线程里 `dlopen("libil2cpp.so",6)` 失败就 `usleep(1000)` 重试，然后逐项 dlsym |
| `ModMgr.Init` 的替换体**不写字段**，只捕获+打日志+尾调原函数 | `0x533b4` 存 MethodInfo、`0x533d4` 置标记、`0x533f0` 打 "captured"、`0x5341c` `br x3` 尾调 |
| hook 库是 Dobby，不是自建 inline hook | `DT_NEEDED libdobby.so`；`UND DobbyHook / DobbyInstrument` |

我们的实现（`app/src/main/cpp/bridge.cpp`）：

```
ggbh_start_mod_support(libDir, modRoot)
  └─ observerThread:  dlopen(libil2cpp.so) 失败 1ms 重试 → resolve api
                      └─ hook il2cpp_runtime_invoke → repl_runtime_invoke
                            └─ 首次调用: installAllHooks()
                                  ├─ hook ModMgr.get_pathModExportData → 返回 modRoot
                                  ├─ hook ModMgr.Init
                                  └─ hook ModMgr.LoadAllMod
```

真机证据（`files/hook.log`）：

```
start_mod_support
observer thread start
libil2cpp loaded by observer
missing 1 exports, first=il2cpp_method_get_pointer   ← 该版本没导出，用 methodPointer 首字段 fallback
il2cpp api resolved
hook il2cpp_runtime_invoke = 0
installAllHooks enter
hook ModMgr.pathModExportData = 0
hook ModMgr.Init = 0
hook ModMgr.LoadAllMod = 0
installAllHooks done
ModMgr.Init CALLED                                    ← 游戏真的走到了
```

关键教训：**钩子必须在 `il2cpp_runtime_invoke` 的首次调用时装**，晚装（比如 sleep 12s 之后）
会错过 `ModMgr.Init`，路径就永远不生效。


## 托管运行时跑通了（hostfxr 三段式）

之前一直卡在 `Threads explicit registering is not previously enabled` / exit(255)。
真正的原因是**缺了原版的两步**（反汇编 libggbhbridge.so 得到）：

```
mono_profiler_create(NULL)
mono_profiler_set_thread_started_callback(prof, managedThreadStarted)   <- 它等于调 coop_aware
mono_thread_set_coop_aware          （0 参数，标记当前线程 [info+0x774]=1）
mono_melonloader_set_thread_checker(shouldSuspendMonoThread)            （等效恒返回 1）
```

装完这两步再走 hostfxr，就能进入托管：

```
runtime config ok (rc=0)
got load_assembly_and_get_function_pointer
entry resolved, invoking
---
boot-probe.txt: managed runtime up at 11:04:32.153
```

两个坑：
- `dotnet_root` 必须指向 `<runtime>/dotnet`（含 `shared/` 和 `host/` 的那层），
  否则 hostfxr 报 `No frameworks were found`
- 入口类型名是 `Bridge.Entry, BridgeRuntime`（我们自己的命名空间），不是原版的 `GGBH.ModBridge.Entry`

## 现在的 Mod 链路（和原版一致）

```
<Init>b__0 配置边界回调  -> clrHost::start() 起托管运行时
                          -> 托管 Entry.Bootstrap 落地（写 boot-probe.txt）
游戏自己调 ConfMgr.Init  -> 我们 hook 打 "ConfMgr.Init entered"
游戏自己调 LoadAllMod    -> 走 ModMgr.get_pathModExportData()，我们返回 files/ModExportData
```

真机日志（`files/hook.log`）：

```
hook ModMgr.pathModExportData = 0
getter self-test returns: /storage/.../files/ModExportData
hook ModMgr original ready callback = 0
hook ModMgr.Init = 0
hook ConfMgr.Init diagnostics = 0
hook ModMgr.LoadAllMod = 0
ModMgr.Init captured; waiting for original DLC configuration callback
<Init>b__0 CALLED (configuration boundary) -> register boundary callback
Starting private development managed runtime
boot-probe.txt: managed runtime up
```

不要自己抢着调 ConfMgr.Init：在托管线程上调会崩在 `libunity.so`
（SIGSEGV @ 0x0，Unity API 只能在主线程用）。交给游戏自己调。
