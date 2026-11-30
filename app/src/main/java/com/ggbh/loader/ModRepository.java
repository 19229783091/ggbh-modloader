package com.ggbh.loader;

import android.content.Context;
import android.util.Log;

import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;
import java.util.zip.ZipEntry;
import java.util.zip.ZipFile;

/**
 * Mod 仓库 + 原子激活。目录语义与原实现对齐：
 *   files/modbridge/repository/<sha256>/{entry.json,payload/...}
 *   <gameRoot>/ModExportData/MB_<id>/{.modbridge-owned, payload/...}
 */
public final class ModRepository {
    private static final String TAG = "GGBHLoader";
    private static final long MAX_FILE   = 512L * 1024 * 1024;
    private static final int  MAX_FILES  = 50000;

    public static final class Entry {
        public String id, title;
        public boolean enabled, hasCode, hasBundles;
        /** 是否是电脑端导出的标准包（必须含 ModExportData.cache 才能被游戏加载）。 */
        public boolean standard = true;
        /** 展示/加载顺序；由 ModOrderEngine 计算后写回 entry.json。 */
        public int order = Integer.MAX_VALUE;
        /** 用户钉住：自动排序不会挪动它。 */
        public boolean pinned;
        public int files;
        public long bytes;
        public File dir;
        /** 实际内容目录（payload/），体检和排序都读它。 */
        public File payload;
    }

    private final File repository;
    final File gameRoot;

    public ModRepository(Context ctx) {
        gameRoot = gameRootOf(ctx);
        repository = new File(ctx.getFilesDir(), "modbridge/repository");
        repository.mkdirs();
    }

    public static File gameRootOf(Context ctx) {
        File ext = ctx.getExternalFilesDir(null);
        return ext != null ? ext : ctx.getFilesDir();
    }

    // ------------------------------------------------------------- discovery

    public List<Entry> entries() {
        List<Entry> out = new ArrayList<>();
        File[] kids = repository.listFiles();
        if (kids == null) return out;
        for (File d : kids) {
            if (!d.isDirectory() || !d.getName().matches("[a-f0-9]{64}")) continue;
            try {
                Entry e = parseEntry(d);
                if (e != null) out.add(e);
            } catch (Throwable t) {
                Log.w(TAG, "bad entry " + d, t);
            }
        }
        Collections.sort(out, (a, b) -> {
            int c = Integer.compare(a.order, b.order);
            return c != 0 ? c : String.valueOf(a.title).compareToIgnoreCase(String.valueOf(b.title));
        });
        return out;
    }

    /** 从 entry.json 还原一个条目；读不出来返回 null（坏条目直接跳过）。 */
    private Entry parseEntry(File d) throws Exception {
        File meta = new File(d, "entry.json");
        if (!meta.isFile()) return null;
        JSONObject j = new JSONObject(RuntimeInstaller.readText(meta));
        Entry e = new Entry();
        e.dir = d;
        e.id = j.getString("id");
        e.title = j.optString("title", e.id.length() >= 8 ? e.id.substring(0, 8) : e.id);
        // 早期文件夹导入把整条路径当标题（Android/鬼谷子/xxx），这里统一收敛成最后一段。
        int slash = e.title.lastIndexOf('/');
        if (slash >= 0 && slash + 1 < e.title.length()) e.title = e.title.substring(slash + 1);
        e.enabled = j.optBoolean("enabled", false);
        e.hasCode = j.optBoolean("hasCode", false);
        e.hasBundles = j.optBoolean("hasBundles", false);
        e.files = j.optInt("files", 0);
        e.bytes = j.optLong("bytes", 0);
        e.standard = j.optBoolean("standard", true);
        e.order = j.optInt("order", Integer.MAX_VALUE);
        e.pinned = j.optBoolean("pinned", false);
        e.payload = resolvePayload(d);
        return e;
    }

    public void setEnabled(Entry e, boolean on) throws Exception {
        if (on && !e.standard)
            throw new IOException("非标准包：缺少 ModExportData.cache，游戏不会加载它，请重新导入电脑端导出的包。");
        e.enabled = on;
        writeEntry(e);
    }

    /** 钉住/取消钉住：只改状态，不参与排序计算。 */
    public void setPinned(Entry e, boolean pinned) throws Exception {
        e.pinned = pinned;
        writeEntry(e);
    }

    /** 把 calculate 出来的顺序落盘（order 字段 + 钉住标记）。 */
    public void applyOrder(List<Entry> ordered) throws Exception {
        for (int i = 0; i < ordered.size(); i++) {
            Entry e = ordered.get(i);
            e.order = i;
            writeEntry(e);
        }
    }

    private void writeEntry(Entry e) throws Exception {
        JSONObject j = new JSONObject();
        j.put("id", e.id);
        j.put("title", e.title);
        j.put("enabled", e.enabled);
        j.put("hasCode", e.hasCode);
        j.put("hasBundles", e.hasBundles);
        j.put("files", e.files);
        j.put("bytes", e.bytes);
        j.put("standard", e.standard);
        j.put("order", e.order);
        j.put("pinned", e.pinned);
        RuntimeInstaller.writeText(new File(e.dir, "entry.json"), j.toString(1));
    }

    static File resolvePayload(File entryDir) {
        File payload = new File(entryDir, "payload");
        return payload.isDirectory() ? payload : entryDir;
    }

    /** 在最多 3 层里找真正的 Mod 根（含 cache 或四个内容目录之一）；找不到返回 null。 */
    public static File findModRoot(File start) {
        return findModRoot(start, 0);
    }

    private static File findModRoot(File d, int depth) {
        if (d == null || !d.isDirectory() || depth > 3) return null;
        if (isModRoot(d)) return d;
        File[] kids = d.listFiles();
        if (kids == null) return null;
        for (File k : kids) {
            if (!k.isDirectory()) continue;
            File hit = findModRoot(k, depth + 1);
            if (hit != null) return hit;
        }
        return null;
    }

    private static boolean isModRoot(File d) {
        if (new File(d, "ModExportData.cache").isFile()) return true;
        for (String sub : new String[]{ "ModCode", "ModAssets", "ModExcel", "ModRes" }) {
            if (new File(d, sub).isDirectory()) return true;
        }
        return false;
    }

    /** 条目的实际内容根：payload 里可能还套着目录（文件夹导入），统一找出来。 */
    public static File content(Entry e) {
        if (e == null) return null;
        File payload = e.payload != null ? e.payload : resolvePayload(e.dir);
        File root = findModRoot(payload);
        return root != null ? root : payload;
    }

    /**
     * 删除一个 Mod：先清掉已激活的 MB_&lt;id&gt;（只清带 .modbridge-owned 的，避免误删
     * 手动拷进来的目录），再删仓库条目本身。
     */
    public void remove(Entry e) throws Exception {
        if (e == null || e.id == null || e.id.isEmpty()) throw new IOException("条目信息不完整");

        File active = new File(new File(gameRoot, "ModExportData"), "MB_" + e.id);
        if (active.isDirectory() && new File(active, ".modbridge-owned").isFile()) {
            RuntimeInstaller.deleteTree(active, active.getParentFile());
        }
        if (e.dir != null && e.dir.isDirectory()) {
            RuntimeInstaller.deleteTree(e.dir, repository);
        }
    }

    // ---------------------------------------------------------------- import

    /**
     * 导入一个 zip / 目录。
     *
     * 标准包（含 ModExportData.cache）照旧只收 cache 所在目录；
     * 非标准包（作者只发了 ModAssets/ModRes 目录、没有 cache）也收进来并标记，
     * 体检/排序照常可用，但**不允许激活**——游戏只认带 cache 的目录。
     */
    /** 导入/激活过程中的进度回调（在后台线程调用，实现方自己切 UI 线程）。 */
    public interface Progress { void on(String phase, long done, long total); }

    public Entry importFrom(File staged, String title) throws Exception {
        return importFrom(staged, title, null);
    }

    public Entry importFrom(File staged, String title, Progress progress) throws Exception {
        File exportCache = findExport(staged, 0);
        boolean standard = exportCache != null;
        String id = digestTree(staged);
        File dest = new File(repository, id);
        if (!dest.isDirectory()) {
            File payload = new File(dest, "payload");
            RuntimeInstaller.mkdirs(payload);
            // 标准包把 cache 同级目录拷到 payload 根；文件夹导入只拷真正的 Mod 根，
            // 避免 payload/Android/鬼谷子/xxx 这类嵌套让类型判定和排序失效。
            File contentRoot = standard ? exportCache.getParentFile() : findModRoot(staged);
            File src = contentRoot != null ? contentRoot : staged;
            long totalFiles = count(src, 0);
            long[] counter = new long[1];
            copyTree(src, payload, 0, counter, totalFiles, progress);
            Entry e = new Entry();
            e.dir = dest;
            e.id = id;
            e.title = title != null ? title : staged.getName();
            e.standard = standard;
            e.enabled = standard;
            e.hasCode = hasExt(staged, ".dll", ".exe", ".so", 0);
            e.hasBundles = hasBundle(staged, 0);
            e.files = count(staged, 0);
            e.bytes = size(staged);
            JSONObject j = new JSONObject();
            j.put("id", e.id);
            j.put("title", e.title);
            j.put("enabled", e.enabled);
            j.put("hasCode", e.hasCode);
            j.put("hasBundles", e.hasBundles);
            j.put("files", e.files);
            j.put("bytes", e.bytes);
            j.put("standard", e.standard);
            j.put("order", Integer.MAX_VALUE);
            j.put("pinned", false);
            RuntimeInstaller.writeText(new File(dest, "entry.json"), j.toString(1));
        }
        return parseEntry(dest);
    }

    /**
     * 从「已在本机仓库磁盘上的暂存目录」导入：同分区直接 rename，不再整包复制一遍。
     * 解压/从 SD 卡拷过来时就已经是单次拷贝了。
     */
    /** 仓库同分区的一次性暂存目录（解压/从 SD 卡拷入后可直接 rename 成正式条目）。 */
    public File newStaging() {
        File d = new File(repository, ".incoming-" + System.nanoTime());
        d.mkdirs();
        return d;
    }

    public Entry importStaged(File staged, String title, Progress progress) throws Exception {
        File exportCache = findExport(staged, 0);
        boolean standard = exportCache != null;
        File root = findModRoot(staged);
        File content = standard ? exportCache.getParentFile() : (root != null ? root : staged);
        String id = digestTree(content);
        File dest = new File(repository, id);
        if (!dest.isDirectory()) {
            File payload = new File(dest, "payload");
            RuntimeInstaller.mkdirs(payload);
            boolean inRepo = content.getCanonicalPath().startsWith(repository.getCanonicalPath() + File.separator);
            boolean moved = false;
            if (inRepo && content.isDirectory()) {
                // 同一分区：rename 秒完成
                try {
                    if (payload.delete() || !payload.exists()) {
                        moved = content.renameTo(payload);
                    }
                } catch (Throwable ignore) { }
            }
            if (!moved || !payload.isDirectory()) {
                long totalFiles = count(content, 0);
                long[] counter = new long[1];
                copyTree(content, payload, 0, counter, totalFiles, progress);
            }
            if (progress != null) progress.on("统计文件", 0, 0);
            Entry fresh = new Entry();
            fresh.dir = dest;
            fresh.id = id;
            fresh.title = title != null ? title : staged.getName();
            fresh.standard = standard;
            fresh.enabled = standard;
            fresh.hasCode = hasExt(payload, ".dll", ".exe", ".so", 0);
            fresh.hasBundles = hasBundle(payload, 0);
            fresh.files = count(payload, 0);
            fresh.bytes = size(payload);
            writeEntry(fresh);
        }
        Entry e = parseEntry(dest);
        if (progress != null) progress.on("导入完成", 1, 1);
        return e;
    }

    public Entry importZip(Context ctx, android.net.Uri uri, String title) throws Exception {
        return importZip(ctx, uri, title, null);
    }

    public Entry importZip(Context ctx, android.net.Uri uri, String title, Progress progress) throws Exception {
        // 解压目标放在仓库同分区，后面 importStaged 可以直接 rename，省掉一次全量复制
        File tmp = newStaging();
        File zip = new File(tmp.getParentFile(), tmp.getName() + ".zip");
        long[] copied = new long[1];
        long totalBytes = -1;
        try (InputStream in = ctx.getContentResolver().openInputStream(uri);
             OutputStream out = new FileOutputStream(zip)) {
            if (in == null) throw new IOException("cannot open uri");
            byte[] buf = new byte[64 * 1024];
            int n;
            while ((n = in.read(buf)) > 0) {
                out.write(buf, 0, n);
                copied[0] += n;
                if (progress != null && copied[0] % (1024 * 1024) < buf.length)
                    progress.on("复制压缩包", copied[0], totalBytes);
            }
        }
        try (ZipFile zf = new ZipFile(zip)) {
            int total = 0;
            for (java.util.Enumeration<? extends ZipEntry> en = zf.entries(); en.hasMoreElements(); ) {
                ZipEntry ze = en.nextElement();
                if (++total > MAX_FILES) throw new IOException("Mod 文件数超限");
                String name = ze.getName().replace('\\', '/');
                if (name.startsWith("__MACOSX")) continue;
                File out = new File(tmp, name).getCanonicalFile();
                if (!out.getCanonicalPath().startsWith(tmp.getCanonicalPath() + File.separator))
                    throw new IOException("压缩包内路径越界: " + name);
                if (ze.isDirectory()) { RuntimeInstaller.mkdirs(out); continue; }
                if (ze.getSize() > MAX_FILE) throw new IOException("单文件超限: " + name);
                RuntimeInstaller.mkdirs(out.getParentFile());
                try (InputStream in = zf.getInputStream(ze); OutputStream os = new FileOutputStream(out)) {
                    byte[] buf = new byte[64 * 1024];
                    int n;
                    while ((n = in.read(buf)) > 0) os.write(buf, 0, n);
                }
                if (progress != null && total % 20 == 0) progress.on("解压文件", total, -1);
            }
        }
        Entry e = importStaged(tmp, title, progress);
        try { RuntimeInstaller.deleteTree(tmp, tmp.getParentFile()); } catch (Throwable ignore) { }
        zip.delete();
        return e;
    }

    public Entry importFrom(File staged, String title) throws Exception {
        return importFrom(staged, title, null);
    }

    public Entry importFrom(File staged, String title, Progress progress) throws Exception {
        File exportCache = findExport(staged, 0);
        boolean standard = exportCache != null;
        String id = digestTree(staged);
        File dest = new File(repository, id);
        if (!dest.isDirectory()) {
            File payload = new File(dest, "payload");
            RuntimeInstaller.mkdirs(payload);
            // 标准包把 cache 同级目录拷到 payload 根；文件夹导入只拷真正的 Mod 根，
            // 避免 payload/Android/鬼谷子/xxx 这类嵌套让类型判定和排序失效。
            File contentRoot = standard ? exportCache.getParentFile() : findModRoot(staged);
            File src = contentRoot != null ? contentRoot : staged;
            long totalFiles = count(src, 0);
            long[] counter = new long[1];
            copyTree(src, payload, 0, counter, totalFiles, progress);
            Entry e = new Entry();
            e.dir = dest;
            e.id = id;
            e.title = title != null ? title : staged.getName();
            e.standard = standard;
            e.enabled = standard;
            e.hasCode = hasExt(staged, ".dll", ".exe", ".so", 0);
            e.hasBundles = hasBundle(staged, 0);
            e.files = count(staged, 0);
            e.bytes = size(staged);
            JSONObject j = new JSONObject();
            j.put("id", e.id);
            j.put("title", e.title);
            j.put("enabled", e.enabled);
            j.put("hasCode", e.hasCode);
            j.put("hasBundles", e.hasBundles);
            j.put("files", e.files);
            j.put("bytes", e.bytes);
            j.put("standard", e.standard);
            j.put("order", Integer.MAX_VALUE);
            j.put("pinned", false);
            RuntimeInstaller.writeText(new File(dest, "entry.json"), j.toString(1));
        }
        return parseEntry(dest);
    }

    /**
     * 从「已在本机仓库磁盘上的暂存目录」导入：同分区直接 rename，不再整包复制一遍。
     * 解压/从 SD 卡拷过来时就已经是单次拷贝了。
     */
    /** 仓库同分区的一次性暂存目录（解压/从 SD 卡拷入后可直接 rename 成正式条目）。 */
    public File newStaging() {
        File d = new File(repository, ".incoming-" + System.nanoTime());
        d.mkdirs();
        return d;
    }

    public Entry importStaged(File staged, String title, Progress progress) throws Exception {
        File exportCache = findExport(staged, 0);
        boolean standard = exportCache != null;
        File root = findModRoot(staged);
        File content = standard ? exportCache.getParentFile() : (root != null ? root : staged);
        String id = digestTree(content);
        File dest = new File(repository, id);
        if (!dest.isDirectory()) {
            File payload = new File(dest, "payload");
            RuntimeInstaller.mkdirs(payload);
            boolean inRepo = content.getCanonicalPath().startsWith(repository.getCanonicalPath() + File.separator);
            boolean moved = false;
            if (inRepo && content.isDirectory()) {
                // 同一分区：rename 秒完成
                try {
                    if (payload.delete() || !payload.exists()) {
                        moved = content.renameTo(payload);
                    }
                } catch (Throwable ignore) { }
            }
            if (!moved || !payload.isDirectory()) {
                long totalFiles = count(content, 0);
                long[] counter = new long[1];
                copyTree(content, payload, 0, counter, totalFiles, progress);
            }
            if (progress != null) progress.on("统计文件", 0, 0);
            Entry fresh = new Entry();
            fresh.dir = dest;
            fresh.id = id;
            fresh.title = title != null ? title : staged.getName();
            fresh.standard = standard;
            fresh.enabled = standard;
            fresh.hasCode = hasExt(payload, ".dll", ".exe", ".so", 0);
            fresh.hasBundles = hasBundle(payload, 0);
            fresh.files = count(payload, 0);
            fresh.bytes = size(payload);
            writeEntry(fresh);
        }
        Entry e = parseEntry(dest);
        if (progress != null) progress.on("导入完成", 1, 1);
        return e;
    }

    // -------------------------------------------------------------- activate

    /** 只动自己写过的东西（.modbridge-owned 标记），切换失败不破坏上一套。 */
    public void activate() throws Exception {
        File modRoot = new File(gameRoot, "ModExportData");
        RuntimeInstaller.mkdirs(modRoot);

        File[] old = modRoot.listFiles();
        if (old != null) for (File d : old) {
            if (d.isDirectory() && d.getName().matches("MB_[a-f0-9]{64}") && new File(d, ".modbridge-owned").isFile()) {
                RuntimeInstaller.deleteTree(d, modRoot);
            }
        }

        List<Entry> on = new ArrayList<>();
        for (Entry e : entries()) if (e.enabled) on.add(e);

        for (Entry e : on) {
            File dst = new File(modRoot, "MB_" + e.id);
            RuntimeInstaller.mkdirs(dst);
            File payload = new File(e.dir, "payload");
            File cache = findExport(payload, 0);
            if (cache == null) throw new IOException("Mod cache missing: " + e.title);
            // 激活目录是游戏实际读取的位置；内容没变就不重复拷贝（大 Mod 第二次启动快很多）
            String digest = digestTree(cache.getParentFile());
            File marker = new File(dst, ".modbridge-digest");
            boolean same = marker.isFile()
                    && digest.equals(String.valueOf(RuntimeInstaller.readText(marker)).trim());
            if (same) {
                Log.i(TAG, "activate reuse " + e.title);
            } else {
                copyTree(cache.getParentFile(), dst, 0);
                RuntimeInstaller.writeText(marker, digest);
            }
            RuntimeInstaller.writeText(new File(dst, ".modbridge-owned"), e.id);
        }
        Log.i(TAG, "activated " + on.size() + " mod(s) into " + modRoot);
    }

    // --------------------------------------------------------------- helpers

    private static File findExport(File dir, int depth) {
        if (depth > 6) return null;
        File[] kids = dir.listFiles();
        if (kids == null) return null;
        for (File f : kids) {
            if (f.isFile() && f.getName().equalsIgnoreCase("ModExportData.cache")) return f;
        }
        for (File f : kids) {
            if (f.isDirectory() && !f.getName().equals("__MACOSX")) {
                File r = findExport(f, depth + 1);
                if (r != null) return r;
            }
        }
        return null;
    }

    private static String digestTree(File dir) throws Exception {
        MessageDigest md = MessageDigest.getInstance("SHA-256");
        List<File> all = new ArrayList<>();
        flatten(dir, all, 0);
        Collections.sort(all, Comparator.comparing(File::getName));
        for (File f : all) {
            String rel = dir.toURI().relativize(f.toURI()).getPath();
            md.update(rel.getBytes("UTF-8"));
            md.update((byte) 0);
            md.update(Long.toString(f.length()).getBytes("UTF-8"));
            md.update((byte) 0);
            if (f.isFile()) try (InputStream in = new FileInputStream(f)) {
                byte[] buf = new byte[32 * 1024];
                int n;
                while ((n = in.read(buf)) > 0) md.update(buf, 0, n);
            }
        }
        byte[] d = md.digest();
        StringBuilder sb = new StringBuilder(64);
        for (byte b : d) sb.append(String.format(Locale.ROOT, "%02x", b));
        return sb.toString();
    }

    private static void flatten(File dir, List<File> out, int depth) {
        if (depth > 12) return;
        File[] kids = dir.listFiles();
        if (kids == null) return;
        for (File f : kids) {
            out.add(f);
            if (f.isDirectory()) flatten(f, out, depth + 1);
        }
    }

    private static void copyTree(File src, File dst, int depth) throws Exception {
        copyTree(src, dst, depth, null, 0, null);
    }

    private static void copyTree(File src, File dst, int depth, long[] counter, long total,
                                 Progress progress) throws Exception {
        if (depth > 12) throw new IOException("目录层级过深");
        if (!src.exists()) return;
        if (src.isDirectory()) {
            RuntimeInstaller.mkdirs(dst);
            File[] kids = src.listFiles();
            if (kids != null) for (File k : kids) copyTree(k, new File(dst, k.getName()), depth + 1, counter, total, progress);
        } else {
            RuntimeInstaller.mkdirs(dst.getParentFile());
            try (InputStream in = new FileInputStream(src); OutputStream out = new FileOutputStream(dst)) {
                byte[] buf = new byte[64 * 1024];
                int n;
                while ((n = in.read(buf)) > 0) out.write(buf, 0, n);
            }
            if (counter != null) {
                counter[0]++;
                if (progress != null) progress.on("复制文件", counter[0], total);
            }
        }
    }

    private static boolean hasExt(File dir, String a, String b, String c, int depth) {
        File[] kids = dir.listFiles();
        if (kids == null || depth > 12) return false;
        for (File f : kids) {
            String n = f.getName().toLowerCase(Locale.ROOT);
            if (f.isFile() && (n.endsWith(a) || n.endsWith(b) || n.endsWith(c))) return true;
            if (f.isDirectory() && hasExt(f, a, b, c, depth + 1)) return true;
        }
        return false;
    }

    private static boolean hasBundle(File dir, int depth) {
        File[] kids = dir.listFiles();
        if (kids == null || depth > 12) return false;
        for (File f : kids) {
            String n = f.getName().toLowerCase(Locale.ROOT);
            if (f.isFile() && (n.endsWith(".ab") || n.endsWith(".bundle") || n.endsWith(".unity3d"))) return true;
            if (f.isDirectory() && hasBundle(f, depth + 1)) return true;
        }
        return false;
    }

    private static int count(File dir, int depth) {
        int n = 0;
        File[] kids = dir.listFiles();
        if (kids == null || depth > 12) return 0;
        for (File f : kids) n += f.isDirectory() ? count(f, depth + 1) : 1;
        return n;
    }

    private static long size(File dir) {
        long n = 0;
        File[] kids = dir.listFiles();
        if (kids == null) return 0;
        for (File f : kids) n += f.isDirectory() ? size(f) : f.length();
        return n;
    }
}
