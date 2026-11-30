package com.ggbh.loader;

import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.util.Log;

import java.io.File;
import java.io.FileOutputStream;
import java.io.RandomAccessFile;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Comparator;
import java.util.Date;
import java.util.List;
import java.util.Locale;

/**
 * 统一日志：Java / native / 托管 三条线都落到同一个目录，界面上可看可复制。
 *
 *   每次进程启动新建 logs/ggbh-<时间戳>.log，同时保留 latest.log 指向最新
 *   native 的 clr-host.log、托管的 ModBridge/runtime.log 也会一起被 dump 出来
 */
public final class AppLog {
    private static final Object LOCK = new Object();
    private static final SimpleDateFormat TS = new SimpleDateFormat("MM-dd HH:mm:ss.SSS", Locale.ROOT);
    private static Context app;
    private static File dir;
    private static File file;

    static synchronized void attach(Context ctx) {
        if (file != null || ctx == null) return;
        try {
            // 注意：attachBaseContext 阶段 getApplicationContext() 还是 null，
            // 只能用传进来的 context 本体，且每一步都要能失败。
            app = ctx;
            File base = null;
            try { base = ctx.getExternalFilesDir(null); } catch (Throwable ignore) { }
            if (base == null) { try { base = ctx.getFilesDir(); } catch (Throwable ignore) { } }
            if (base == null) return;

            dir = new File(base, "logs");
            if (!dir.isDirectory() && !dir.mkdirs()) dir = base;

            String stamp = new SimpleDateFormat("yyyyMMdd-HHmmss", Locale.ROOT).format(new Date());
            file = new File(dir, "ggbh-" + stamp + ".log");
            prune();
            i("AppLog", "=== session start " + stamp + " uid=" + android.os.Process.myPid() + " ===");
        } catch (Throwable t) {
            Log.e("AppLog", "attach failed", t);
        }
    }

    static File currentFile() { return file; }
    static File logDir() { return dir; }

    static void i(String tag, String msg) { write("I", tag, msg, null); }
    static void w(String tag, String msg) { write("W", tag, msg, null); }
    static void e(String tag, String msg, Throwable t) { write("E", tag, msg, t); }

    static void e(String tag, Throwable t) { write("E", tag, String.valueOf(t), t); }

    private static void write(String level, String tag, String msg, Throwable t) {
        String line = TS.format(new Date()) + " " + level + "/" + tag + ": " + msg;
        switch (level) {
            case "E": Log.e(tag, msg, t); break;
            case "W": Log.w(tag, msg); break;
            default:  Log.i(tag, msg); break;
        }
        synchronized (LOCK) {
            if (file == null) return;
            try (FileOutputStream out = new FileOutputStream(file, true)) {
                StringBuilder sb = new StringBuilder(line).append('\n');
                if (t != null) {
                    sb.append(Log.getStackTraceString(t));
                    if (!sb.toString().endsWith("\n")) sb.append('\n');
                }
                out.write(sb.toString().getBytes("UTF-8"));
            } catch (Throwable ignore) { }
        }
    }

    /**
     * 合并 dump：本次会话 + native + 托管 + 旧版 Diag，按文件顺序拼。
     *
     * 路径要点：native 的 hook.log 在 files/ 根，托管与 hostfxr 的日志在
     * files/ModExportData/ 下（HostActivity 的 modRoot），不在 files/ 根。
     */
    static String dump(Context ctx, int maxLines) {
        File base = ctx.getExternalFilesDir(null);
        if (base == null) base = ctx.getFilesDir();
        File modRoot = new File(base, "ModExportData");

        List<File> sources = new ArrayList<>();
        if (file != null) sources.add(file);                       // 本次 Java 会话
        sources.add(new File(modRoot, "ModBridge/runtime.log"));   // 托管运行时主日志
        sources.add(new File(base, "hook.log"));                   // native hook 证据
        sources.add(new File(modRoot, "compat-probes.log"));       // 兼容探针结果
        sources.add(new File(modRoot, "clr-host.log"));            // hostfxr 引导
        sources.add(new File(base, "ggbh-diag.log"));              // 崩溃 / 预检
        sources.add(new File(modRoot, "ModBridge/runtime.json"));  // 最新状态快照
        sources.add(new File(modRoot, "boot-probe.txt"));

        StringBuilder sb = new StringBuilder();
        sb.append("设备: ").append(android.os.Build.MANUFACTURER).append(' ')
          .append(android.os.Build.MODEL).append("  API ").append(android.os.Build.VERSION.SDK_INT)
          .append("  ").append(Arrays.toString(android.os.Build.SUPPORTED_ABIS)).append('\n');
        sb.append("日志目录: ").append(dir != null ? dir.getAbsolutePath() : "?").append('\n');
        sb.append("Mod 目录: ").append(modRoot.getAbsolutePath()).append("\n\n");

        List<File> present = new ArrayList<>();
        for (File f : sources) if (f != null && f.isFile() && f.length() > 0) present.add(f);
        if (present.isEmpty()) {
            sb.append("(没有可读日志)\n");
            return sb.toString();
        }

        int perFile = Math.max(40, maxLines / present.size());
        for (File f : present) {
            sb.append("----- ").append(f.getName())
              .append(" (").append(f.length()).append(" B) -----\n");
            sb.append(tail(f, perFile));
            sb.append('\n');
        }
        return sb.toString();
    }

    static void copyToClipboard(Context ctx, String text) {
        try {
            ClipboardManager cm = (ClipboardManager) ctx.getSystemService(Context.CLIPBOARD_SERVICE);
            if (cm != null) cm.setPrimaryClip(ClipData.newPlainText("ggbh-log", text));
        } catch (Throwable ignore) { }
    }

    private static String tail(File f, int lines) {
        lines = Math.max(20, lines);
        try (RandomAccessFile raf = new RandomAccessFile(f, "r")) {
            long len = raf.length();
            int chunk = 64 * 1024;
            long pos = Math.max(0, len - chunk);
            byte[] buf = new byte[(int) (len - pos)];
            raf.seek(pos);
            raf.readFully(buf);
            String text = new String(buf, "UTF-8");
            // Android 写出来的 UTF-8 常带 BOM，直接显示会变成乱码首字符
            if (!text.isEmpty() && text.charAt(0) == '\uFEFF') text = text.substring(1);
            String[] all = text.split("\n");
            int from = Math.max(0, all.length - lines);
            // 从文件中段开始读时，首行是被切断的半截，丢掉
            if (pos > 0 && from == 0 && all.length > 1) from = 1;
            StringBuilder sb = new StringBuilder();
            for (int i = from; i < all.length; i++) sb.append(all[i]).append('\n');
            return sb.toString();
        } catch (Throwable t) {
            return "(读取失败: " + t.getMessage() + ")\n";
        }
    }

    /** 只保留最近 10 个会话日志，避免外部目录无限膨胀。 */
    private static void prune() {
        if (dir == null) return;
        File[] files = dir.listFiles((d, n) -> n.startsWith("ggbh-") && n.endsWith(".log"));
        if (files == null || files.length <= 10) return;
        Arrays.sort(files, Comparator.comparingLong(File::lastModified));
        for (int i = 0; i < files.length - 10; i++) files[i].delete();
    }
}
