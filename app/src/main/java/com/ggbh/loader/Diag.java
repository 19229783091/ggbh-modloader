package com.ggbh.loader;

import android.content.Context;
import android.os.Build;
import android.util.Log;

import java.io.File;
import java.io.FileOutputStream;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;

/**
 * 落盘诊断：不依赖 logcat、不依赖 Shizuku。
 * 位置：<外部files>/ggbh-diag.log（用文件管理器直接能看，发给我也行）
 */
final class Diag {
    private static final String TAG = "GGBHLoader";
    private static File lastFile;

    static File file(Context ctx) {
        File dir = ctx.getExternalFilesDir(null);
        if (dir == null) dir = ctx.getFilesDir();
        return new File(dir, "ggbh-diag.log");
    }

    static void d(Context ctx, String tag, Throwable t) {
        AppLog.attach(ctx);
        AppLog.e("Diag", tag + "  (" + Build.MANUFACTURER + " " + Build.MODEL + " api=" + Build.VERSION.SDK_INT + ")", t);
        String ts = new SimpleDateFormat("MM-dd HH:mm:ss.SSS", Locale.ROOT).format(new Date());
        StringBuilder sb = new StringBuilder();
        sb.append("[").append(ts).append("] ").append(tag).append('\n');
        sb.append("  device: ").append(Build.MANUFACTURER).append(' ').append(Build.MODEL)
          .append(" api=").append(Build.VERSION.SDK_INT)
          .append(" abis=").append(String.join(",", Build.SUPPORTED_ABIS)).append('\n');
        if (t != null) sb.append(Log.getStackTraceString(t)).append('\n');
        sb.append('\n');
        String text = sb.toString();

        Log.e(TAG, tag, t);
        try {
            File f = file(ctx);
            lastFile = f;
            try (FileOutputStream out = new FileOutputStream(f, true)) {
                out.write(text.getBytes("UTF-8"));
                out.getFD().sync();
            }
        } catch (Throwable ignore) { }
    }

    static void i(Context ctx, String line) {
        d(ctx, line, null);
    }

    static String lastPath(Context ctx) {
        File f = AppLog.currentFile();
        return f != null ? f.getAbsolutePath() : file(ctx).getAbsolutePath();
    }
}
