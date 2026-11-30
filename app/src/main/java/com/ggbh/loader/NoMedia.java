package com.ggbh.loader;

import android.util.Log;

import java.io.File;
import java.io.IOException;

/**
 * 共享存储上放 `.nomedia`，让系统媒体扫描器跳过这个目录。
 *
 * <p>Mod 包里大量 .png/.jpg（立绘、图标、资源图），只要落在会被扫描的目录
 * （例如 /sdcard/Android/鬼谷子、/sdcard/鬼谷子 这种非 data/obb 目录），
 * 就会被图库收录，用户会看到「导入 Mod 后相册多了一堆图」。
 * 我们自己写入的目录一律盖 .nomedia；用户的源目录只在我们确实往里写时才盖。
 */
final class NoMedia {
    private static final String TAG = "GGBHLoader";

    private NoMedia() { }

    /** 只在共享存储（/storage/emulated/... 或 /sdcard）上动手；应用私有目录本来就不被扫描。 */
    static void guard(File dir) {
        if (dir == null) return;
        try {
            String path = dir.getCanonicalPath();
            if (!(path.startsWith("/storage/emulated/") || path.startsWith("/sdcard/"))) return;
            if (!dir.isDirectory()) return;
            File marker = new File(dir, ".nomedia");
            if (marker.isFile()) return;
            // 空文件即可；写入失败只记日志，不影响主流程
            if (!marker.createNewFile() && !marker.isFile()) {
                Log.w(TAG, "cannot create " + marker);
            }
        } catch (IOException | SecurityException e) {
            Log.w(TAG, "nomedia failed for " + dir, e);
        }
    }

    /** 递归给整棵树盖 .nomedia（目录多时别每层都调，只在关键根上盖一次即可）。 */
    static void guardTree(File root, int depth) {
        if (root == null || depth > 6) return;
        guard(root);
        File[] kids = root.listFiles();
        if (kids == null) return;
        for (File f : kids) {
            if (f.isDirectory()) guardTree(f, depth + 1);
        }
    }
}
