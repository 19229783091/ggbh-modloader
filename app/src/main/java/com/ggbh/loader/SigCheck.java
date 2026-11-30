package com.ggbh.loader;

import android.content.Context;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.content.pm.Signature;
import android.os.Build;
import android.util.Log;

import java.io.File;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.List;

/**
 * 引擎定位器。
 *
 * 多渠道兼容策略（按优先级）：
 *   1. 精确包名 com.guigugame.guigubahuang
 *   2. 该包名的渠道变体：com.guigugame.guigubahuang.<suffix>
 *   3. 引擎特征扫描：nativeLibraryDir 里同时有 libil2cpp.so + libunity.so + libmain.so，
 *      且应用名含"鬼谷"/"guigu"（兜底，覆盖改名后的分发包）
 *
 * 证书校验默认关闭（STRICT_CERT_SHA256 为空数组）。需要锁定时把渠道包的
 * SHA-256 填进去即可，检测到的实际哈希每次都会打到日志里，方便直接抄。
 */
public final class SigCheck {
    private static final String TAG = "GGBHLoader";
    static final String BASE_PKG = "com.guigugame.guigubahuang";

    /** 留空 = 不校验签名（多渠道兼容）。填了就只接受列表内的证书。 */
    private static final String[] STRICT_CERT_SHA256 = {};

    static String gamePkg;
    static String gameApk;
    static String gameCert;
    static String gameVer;
    static ApplicationInfo gameInfo;

    static void verify(Context ctx) throws Exception {
        PackageManager pm = ctx.getPackageManager();
        List<PackageInfo> all = pm.getInstalledPackages(0);

        PackageInfo hit = exact(all, BASE_PKG);
        String how = "exact";
        if (hit == null) { hit = byPrefix(all, BASE_PKG + "."); how = "channel-suffix"; }
        if (hit == null) { hit = byEngine(pm, all); how = "engine-scan"; }
        if (hit == null)
            throw new SecurityException("未找到已安装的原版客户端（需要含 libunity/libil2cpp/libmain 的 arm64 构建）");

        gameInfo = hit.applicationInfo;
        gamePkg  = hit.packageName;
        gameApk  = gameInfo.sourceDir;

        String libDir = gameInfo.nativeLibraryDir;
        for (String so : new String[]{"libunity.so", "libil2cpp.so", "libmain.so"}) {
            File f = new File(libDir, so);
            if (!f.isFile() || f.length() < 4096)
                throw new SecurityException("引擎库缺失: " + so + " @ " + libDir);
        }

        gameCert = certHash(pm, hit);
        gameVer  = hit.versionName;
        Log.i(TAG, "engine found by=" + how
                + " pkg=" + gamePkg
                + " ver=" + hit.versionName
                + " apk=" + gameApk
                + " abi=" + libDir
                + " cert=" + (gameCert == null ? "?" : gameCert));

        if (STRICT_CERT_SHA256.length > 0) {
            boolean ok = false;
            for (String s : STRICT_CERT_SHA256) ok |= s.equalsIgnoreCase(gameCert);
            if (!ok) throw new SecurityException("签名不在白名单: " + gameCert);
        }
        Log.i(TAG, "signature check: " + (STRICT_CERT_SHA256.length == 0 ? "disabled (multi-channel)" : "enforced"));
    }

    // ------------------------------------------------------------ discovery

    private static PackageInfo exact(List<PackageInfo> all, String pkg) {
        for (PackageInfo pi : all) if (pkg.equals(pi.packageName)) return pi;
        return null;
    }

    private static PackageInfo byPrefix(List<PackageInfo> all, String prefix) {
        List<PackageInfo> hits = new ArrayList<>();
        for (PackageInfo pi : all) if (pi.packageName.startsWith(prefix)) hits.add(pi);
        return hits.isEmpty() ? null : pickRichest(hits);
    }

    /** 兜底：挑出真的带 Unity IL2CPP 引擎的包。 */
    private static PackageInfo byEngine(PackageManager pm, List<PackageInfo> all) {
        List<PackageInfo> hits = new ArrayList<>();
        for (PackageInfo pi : all) {
            ApplicationInfo ai = pi.applicationInfo;
            if (ai == null || ai.nativeLibraryDir == null) continue;
            if (!new File(ai.nativeLibraryDir, "libil2cpp.so").isFile()) continue;
            if (!new File(ai.nativeLibraryDir, "libunity.so").isFile()) continue;

            String label;
            try { label = String.valueOf(pm.getApplicationLabel(ai)); } catch (Throwable t) { label = ""; }
            if (label.contains("鬼谷") || label.toLowerCase().contains("guigu")
                    || pi.packageName.contains("guigubahuang")) {
                hits.add(pi);
            }
        }
        return hits.isEmpty() ? null : pickRichest(hits);
    }

    /** 多个候选时取"最像完整安装"的那个：有 assets、版本号最高。 */
    private static PackageInfo pickRichest(List<PackageInfo> hits) {
        PackageInfo best = hits.get(0);
        for (PackageInfo pi : hits) {
            long a = versionCode(pi), b = versionCode(best);
            if (a > b) best = pi;
        }
        return best;
    }

    private static long versionCode(PackageInfo pi) {
        return pi.versionCode;
    }

    // -------------------------------------------------------------- helpers

    private static String certHash(PackageManager pm, PackageInfo pi) {
        try {
            PackageInfo full;
            Signature[] sigs;
            if (Build.VERSION.SDK_INT >= 28) {
                full = pm.getPackageInfo(pi.packageName, PackageManager.GET_SIGNING_CERTIFICATES);
                sigs = full.signingInfo == null ? null : full.signingInfo.getApkContentsSigners();
            } else {
                full = pm.getPackageInfo(pi.packageName, PackageManager.GET_SIGNATURES);
                sigs = full.signatures;
            }
            if (sigs == null || sigs.length == 0) return null;
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            byte[] d = md.digest(sigs[0].toByteArray());
            StringBuilder sb = new StringBuilder(d.length * 2);
            for (byte b : d) sb.append(String.format("%02x", b));
            return sb.toString();
        } catch (Throwable t) {
            return null;
        }
    }
}
