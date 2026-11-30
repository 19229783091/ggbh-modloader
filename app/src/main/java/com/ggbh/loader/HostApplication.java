package com.ggbh.loader;

import android.app.Application;
import android.content.Context;
import android.content.pm.ApplicationInfo;
import android.util.Log;

import java.io.ByteArrayOutputStream;
import java.io.FileInputStream;

/**
 * 双进程入口。:modmanager 只跑 UI；:game 才装配引擎。
 *
 * 关键动作全部集中在 attachBaseContext：这一刻系统还没解析任何组件，
 * 是把 ActivityThread.mPackageInfo.mClassLoader 换掉的唯一窗口期。
 */
public final class HostApplication extends Application {
    private static final String TAG = "GGBHLoader";

    static ClassLoader gameLoader;
    static ApplicationInfo gameInfo;
    static String        gameApk;
    static String        hostLibDir;      // 宿主自己的 so 目录（改名前的原始值）
    static boolean       gameProcess;
    static String        fatal;          // 装配期致命错误，交给 HostActivity 显示

    @Override
    protected void attachBaseContext(Context base) {
        super.attachBaseContext(base);
        AppLog.attach(base);
        hostLibDir = getApplicationInfo().nativeLibraryDir;   // 未被任何改写污染的原始值
        gameProcess = readCmdline().endsWith(":game");
        AppLog.i(TAG, "process=" + readCmdline() + " hostLib=" + hostLibDir
                + " gameProcess=" + gameProcess);
        if (!gameProcess) return;

        try {
            // 方案1：登录/隐私链路。仅在组件齐全时启用，失败不阻断游戏启动但会记录。
            LoginBridge.install(this);
            LoginBridge.verifyOriginal(this);

            SigCheck.verify(this);                  // 多渠道引擎定位（签名校验默认关闭）
            gameApk  = SigCheck.gameApk;
            gameInfo = SigCheck.gameInfo;

            gameLoader = new GameClassLoader(
                    getPackageCodePath() + ":" + gameApk,   // 宿主 dex + 原游戏 dex
                    getCodeCacheDir().getAbsolutePath(),
                    gameInfo.nativeLibraryDir,
                    getClassLoader());

            // 让系统后续所有组件解析都落到 gameLoader（原包的 TapTap / billing Activity 靠这个活）
            Object pkgInfo = Reflect.get(Reflect.field(getBaseContext().getClass(), "mPackageInfo"), getBaseContext());
            Reflect.set(Reflect.field(pkgInfo.getClass(), "mClassLoader"), pkgInfo, gameLoader);
            Thread.currentThread().setContextClassLoader(gameLoader);

            // 注意：不能改宿主自己的 ApplicationInfo.nativeLibraryDir。
            // 改了之后 System.loadLibrary("ggbhbridge") 会跑去游戏目录找，直接挂。
            // 游戏 so 的加载交给 NativeBridge.preload() 用绝对路径 dlopen。

            AppLog.i(TAG, "shared game loader installed: " + gameApk);

        } catch (Throwable t) {
            fatal = Log.getStackTraceString(t);
            Diag.d(this, "attachBaseContext failed", t);
        }
    }

    private static String readCmdline() {
        try (FileInputStream in = new FileInputStream("/proc/self/cmdline")) {
            ByteArrayOutputStream bos = new ByteArrayOutputStream();
            byte[] buf = new byte[256];
            int n;
            while ((n = in.read(buf)) > 0) bos.write(buf, 0, n);
            return new String(bos.toByteArray(), "UTF-8").trim();
        } catch (Throwable t) {
            return "";
        }
    }
}
