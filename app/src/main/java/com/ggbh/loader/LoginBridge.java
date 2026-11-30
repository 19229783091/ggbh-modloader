package com.ggbh.loader;

import android.content.Context;
import android.util.Log;

import java.io.File;

/**
 * 方案1：登录链路兼容接入。
 * <p>
 * 优先使用朋友版闭源组件（libggbhprivacy.so + com.guigugame.modhost.LoginPrivacy），
 * 仅在组件存在时启用；缺失时不伪装成功，避免误导。
 */
public final class LoginBridge {
    private static final String TAG = "GGBHLogin";
    private static volatile boolean attempted;
    private static volatile boolean installed;
    private static volatile String reason;

    private LoginBridge() {}

    public static synchronized void install(Context ctx) {
        if (attempted) return;
        attempted = true;
        try {
            if (!hasLoginPrivacyClass()) {
                reason = "缺少 LoginPrivacy 类";
                AppLog.w(TAG, reason);
                return;
            }
            if (!hasNative(ctx, "libggbhprivacy.so")) {
                reason = "缺少 libggbhprivacy.so";
                AppLog.w(TAG, reason);
                return;
            }
            // 调用闭源/兼容类：com.guigugame.modhost.LoginPrivacy.install()
            Class<?> cls = Class.forName("com.guigugame.modhost.LoginPrivacy");
            cls.getMethod("install").invoke(null);
            installed = true;
            reason = "ok";
            AppLog.i(TAG, "LoginPrivacy.install ok");
        } catch (Throwable t) {
            reason = String.valueOf(t.getMessage());
            AppLog.e(TAG, "LoginPrivacy.install failed", t);
        }
    }

    public static synchronized void verifyOriginal(Context ctx) {
        try {
            if (!hasLoginPrivacyClass()) return;
            Class<?> cls = Class.forName("com.guigugame.modhost.LoginPrivacy");
            cls.getMethod("verifyOriginal", Context.class).invoke(null, ctx);
            AppLog.i(TAG, "LoginPrivacy.verifyOriginal ok");
        } catch (Throwable t) {
            AppLog.w(TAG, "LoginPrivacy.verifyOriginal: " + t);
        }
    }

    public static boolean isInstalled() { return installed; }
    public static String reason() { return reason; }

    private static boolean hasLoginPrivacyClass() {
        try {
            Class.forName("com.guigugame.modhost.LoginPrivacy");
            return true;
        } catch (Throwable t) {
            return false;
        }
    }

    private static boolean hasNative(Context ctx, String name) {
        try {
            String libDir = ctx.getApplicationInfo().nativeLibraryDir;
            if (libDir != null && new File(libDir, name).isFile()) return true;
        } catch (Throwable ignored) {}
        // 兼容：部分安装环境 nativeLibraryDir 未包含我们打包的额外 so 时，检查 APK/lib
        return false;
    }
}
