package com.ggbh.loader;

import android.content.Context;
import android.util.Log;

import java.io.BufferedInputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;

/**
 * assets/modbridge/runtime.zip -> files/modbridge/runtime
 * 用 install/previous 双目录 + payload 哈希做原子升级，失败可回滚。
 */
public final class RuntimeInstaller {
    private static final String TAG = "GGBHLoader";
    private static final String STAMP = "runtime.payload";   // 打包脚本写入的 sha256

    static File install(Context ctx) throws Exception {
        File base = new File(ctx.getFilesDir(), "modbridge");
        File live = new File(base, "runtime");
        File next = new File(base, "runtime-install");
        File prev = new File(base, "runtime-previous");
        File stamp = new File(base, STAMP);

        String want = readAssetText(ctx, "modbridge/" + STAMP);
        boolean fresh = live.isDirectory()
                && stamp.isFile()
                && want != null
                && want.trim().equals(readText(stamp).trim());
        if (fresh) {
            Log.i(TAG, "runtime up to date");
            return live;
        }

        deleteTree(next, base);
        mkdirs(next);
        mkdirs(next.getParentFile());

        try (InputStream raw = ctx.getAssets().open("modbridge/runtime.zip");
             ZipInputStream zin = new ZipInputStream(new BufferedInputStream(raw))) {
            ZipEntry e;
            byte[] buf = new byte[64 * 1024];
            while ((e = zin.getNextEntry()) != null) {
                File out = within(next, e.getName());
                if (e.isDirectory()) { mkdirs(out); continue; }
                mkdirs(out.getParentFile());
                try (FileOutputStream fos = new FileOutputStream(out)) {
                    int n;
                    while ((n = zin.read(buf)) > 0) fos.write(buf, 0, n);
                    fos.getFD().sync();
                }
                zin.closeEntry();
            }
        }

        deleteTree(prev, base);
        if (live.exists() && !live.renameTo(prev)) throw new java.io.IOException("cannot park old runtime");
        if (!next.renameTo(live)) {
            if (prev.isDirectory()) prev.renameTo(live);       // 回滚
            throw new java.io.IOException("cannot promote runtime");
        }
        deleteTree(prev, base);
        if (want != null) writeText(stamp, want.trim());
        Log.i(TAG, "runtime installed at " + live);
        return live;
    }

    private static File within(File root, String name) throws Exception {
        File f = new File(root, name).getCanonicalFile();
        if (!f.getCanonicalPath().startsWith(root.getCanonicalPath() + File.separator))
            throw new SecurityException("zip entry escapes root: " + name);
        return f;
    }

    static void mkdirs(File d) throws Exception {
        if (d.isDirectory()) return;
        if (!d.mkdirs() && !d.isDirectory()) throw new java.io.IOException("mkdir failed: " + d);
    }

    static void deleteTree(File f, File root) throws Exception {
        if (!f.exists()) return;
        if (!f.getCanonicalPath().startsWith(root.getCanonicalPath())) return;
        File[] kids = f.listFiles();
        if (kids != null) for (File k : kids) deleteTree(k, root);
        f.delete();
    }

    private static String readAssetText(Context ctx, String path) {
        try (InputStream in = ctx.getAssets().open(path)) {
            byte[] b = new byte[256];
            int n = in.read(b);
            return n <= 0 ? null : new String(b, 0, n, "UTF-8");
        } catch (Throwable t) { return null; }
    }

    static String readText(File f) {
        try (java.io.FileInputStream in = new java.io.FileInputStream(f)) {
            byte[] b = new byte[(int) f.length()];
            int off = 0, n;
            while (off < b.length && (n = in.read(b, off, b.length - off)) > 0) off += n;
            return new String(b, 0, off, "UTF-8");
        } catch (Throwable t) { return ""; }
    }

    static void writeText(File f, String s) throws Exception {
        try (FileOutputStream out = new FileOutputStream(f)) {
            out.write(s.getBytes("UTF-8"));
            out.getFD().sync();
        }
    }
}
