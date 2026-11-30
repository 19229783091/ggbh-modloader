# Android Il2CppInterop runtime 1.5.0

这两个 DLL 来自 Il2CppInterop v1.5.0 源码的独立构建，用于 Android Mono/.NET 8 宿主。

修改：IL2CPP.cs 的 200 个 P/Invoke 从 GameAssembly 改为 libil2cpp.so；InjectorHelpers 的加载名称和模块过滤接受 libil2cpp.so。完整补丁见 ../../evidence/interop-subtask/runtime-android-full.patch。

Il2CppInterop.Runtime.dll SHA256: b4fd505cc0b9441d039107aa8bc9f7bcfa030d9f891c390191d7835d9f935d6c

真机已验证基础代理：UnityMain 上 g.mod.loadedModCount=1。ClassInjector、managed delegate 注入和 ARM64 xref/Harmony 后端另待验证；仅更名模块不会自动移植这些能力。

03-pack-runtime.sh 默认使用本目录覆盖 NuGet 的桌面 Runtime/Common；可用 ANDROID_INTEROP_RUNTIME_DIR 显式选择其它目录。
