package com.guigugame.modhost;

import android.content.Context;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.content.pm.Signature;
import android.os.Build;
import android.util.Log;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;

import java.security.MessageDigest;
import java.util.Locale;

public final class LoginPrivacy {
    private static final String GAME = "com.guigugame.guigubahuang";
    private static final String GAME_CERT = "aff120fa55023db5a8fe45248756ddad05188d3fb7e0a5050a37290444a74148";
    private static boolean installed;

    private LoginPrivacy() {}

    public static synchronized void install() {
        if (installed) return;
        try {
            System.loadLibrary("ggbhprivacy");
            String abi = Build.SUPPORTED_ABIS.length == 0 ? "" : Build.SUPPORTED_ABIS[0];
            int mode = nativeInstall(abi.startsWith("x86"));
            if (mode != 0) {
                installed = true;
                Log.i("ModBridgePrivacy", "Account log protection ready; mode=" + mode);
                return;
            }
            throw new SecurityException("无法启用登录日志保护，请勿在此环境登录");
        } catch (SecurityException e) {
            throw e;
        } catch (Throwable t) {
            throw new SecurityException("无法启用登录日志保护，请勿在此环境登录", t);
        }
    }

    public static void verifyOriginal(Context ctx) throws Exception {
        PackageManager pm = ctx.getPackageManager();
        Signature[] sigs;
        if (Build.VERSION.SDK_INT >= 28) {
            PackageInfo pi = pm.getPackageInfo(GAME, PackageManager.GET_SIGNING_CERTIFICATES);
            sigs = pi.signingInfo == null ? null : pi.signingInfo.getApkContentsSigners();
        } else {
            sigs = pm.getPackageInfo(GAME, PackageManager.GET_SIGNATURES).signatures;
        }
        if (sigs == null || sigs.length != 1) {
            throw new SecurityException("无法核验原游戏发行签名");
        }
        byte[] digest = MessageDigest.getInstance("SHA-256").digest(sigs[0].toByteArray());
        StringBuilder sb = new StringBuilder(64);
        for (byte b : digest) sb.append(String.format(Locale.ROOT, "%02x", b & 0xff));
        if (!GAME_CERT.contentEquals(sb)) {
            throw new SecurityException("原游戏发行签名不匹配，请安装官方原版");
        }
    }

    public static void secureWebView(WebView view, WebViewClient original) {
        WebView.setWebContentsDebuggingEnabled(false);
        WebSettings s = view.getSettings();
        s.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        s.setAllowContentAccess(false);
        s.setAllowFileAccess(false);
        s.setAllowFileAccessFromFileURLs(false);
        s.setAllowUniversalAccessFromFileURLs(false);
        view.setWebViewClient(new LoginWebViewClient(original));
    }

    private static native int nativeInstall(boolean x86);
}
