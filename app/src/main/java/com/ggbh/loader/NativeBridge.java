package com.ggbh.loader;

import java.util.HashMap;

/**
 * libggbhbridge.so 的 JNI 门面。
 * native 侧顺序：dlopen 游戏 so -> 定位 libil2cpp -> 起 CoreCLR -> 加载 BridgeRuntime.dll
 */
public final class NativeBridge {
    static {
        // 用绝对路径加载，避开 nativeLibraryDir 被改写/多 namespace 的情况
        String dir = HostApplication.hostLibDir;
        if (dir != null) {
            System.load(dir + "/libggbhbridge.so");
        } else {
            System.loadLibrary("ggbhbridge");
        }
    }

    static {
        // 管理器侧 bundle 转换宿主（独立 so，不加载 il2cpp）
        String dir = HostApplication.hostLibDir;
        if (dir != null) {
            System.load(dir + "/libggbhprepare.so");
        } else {
            System.loadLibrary("ggbhprepare");
        }
    }

    /** 导入期 bundle 转换：json={Source,Destination,Result}；返回 0 成功。 */
    static native int nativeConvert(String runtimeDir, byte[] json);

    /** 预加载原游戏 so（RTLD_GLOBAL），让 Unity 的 System.loadLibrary 命中已加载模块。 */
    static native int preload(String nativeLibraryDir);

    /** 起 CLR + 托管入口；返回 0 成功，其余为错误码（见 bridge.cpp 的错误表）。 */
    static native int bootstrap(String runtimeRoot, String bridgeDll, String modRoot);

    /** il2cpp domain 是否已就绪（Unity 初始化后才有值）。 */
    static native boolean engineReady();

    /** 照原版：起 observer 线程，hook il2cpp_runtime_invoke，首次调用时装全部 Mod 钩子。 */
    static native int startModSupport(String gameNativeLibDir, String modRoot, String runtimeRoot, String bridgeDll);

    /** 自研 Mod：hook ModMgr.Init，在引擎线程把 pathModExportData 写进去。 */
    static native int hookModInit();

    /** 自研 Mod：hook LoadAllMod，加载完打一行 loadedModCount。 */
    static native int hookLoadAll();

    /** 自研 Mod：hook ModMgr.get_pathModExportData()，让游戏自己去我们的目录加载。 */
    static native int installPathHook(String modRoot);

    /** 自研 Mod：hook il2cpp_init，在引擎线程上装配 Mod 支持。 */
    static native int installInitHook(String modRoot);

    /** 自研 Mod：把 ModMgr.pathModExportData 指向我们的 mod 目录。 */
    static native int setModRoot(String path);

    /** 自研 Mod：调用游戏自己的 ModMgr.LoadAllMod()。 */
    static native int loadAllMods();

    /** 自研 Mod：读 ModMgr.get_loadedModCount()。 */
    static native int loadedModCount();

    /** 自研 Mod 引导：起线程等 il2cpp domain，再枚举 Mod 相关类的方法（第一阶段）。 */
    static native int startModHook(String gameNativeLibDir);

    /** 自研 Mod 接口：枚举类方法（决定 hook 谁）。 */
    static native String dumpMethods(String assembly, String namesp, String klass);

    /** 自研 Mod 接口：读游戏自己的 ModMgr.pathModExportData。 */
    static native String readModPath();

    /** 自研 Mod 接口：按类名+方法名取函数地址。 */
    static native long findMethod(String assembly, String namesp, String klass, String method, int paramCount);

    /** 给托管侧 detour 门面用的两个导出，由 C# 通过 DllImport 直接调用。 */
    // ggbh_mod_hook(void* target, void* replace, void** origin) -> void*
    // ggbh_mod_unhook(void* target)
}
