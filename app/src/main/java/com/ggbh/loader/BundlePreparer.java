package com.ggbh.loader;

import android.content.Context;
import android.util.Log;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.RandomAccessFile;
import java.nio.channels.FileLock;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Locale;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;

/**
 * 导入期资源准备：把 Mod 里的 PC AssetBundle 转成 Android 可加载的 bundle，
 * 写入 filesDir/modbridge/prepared-bundles/v1/&lt;id&gt;/{files,records,ready.json}。
 * 运行时只读缓存，不再转换（与原版架构一致）。
 */
public final class BundlePreparer {
    private static final String TAG = "GGBHPrepare";
    private static final String[] EXT = {".ab", ".bundle", ".unity3d"};

    private BundlePreparer() {}

    public static void prepare(Context ctx, ModRepository.Entry entry) throws Exception {
        if (entry == null) return;
        File payload = new File(entry.dir, "payload");
        if (!payload.isDirectory()) return;
        File root = findExportRoot(payload, 0);
        if (root == null) return;
        List<File> bundles = new ArrayList<>();
        collect(root, bundles, 0);
        File manifestBundle = new File(root, "ModRes/AssetBundle/AssetBundle");
        if (manifestBundle.isFile()) bundles.add(manifestBundle);
        if (bundles.isEmpty()) { Log.i(TAG, "no bundles: " + entry.title); return; }

        File cache = new File(ctx.getFilesDir(), "modbridge/prepared-bundles/v1/" + entry.id);
        File files = new File(cache, "files");
        File records = new File(cache, "records");
        mkdirs(files);
        mkdirs(records);

        try (RandomAccessFile raf = new RandomAccessFile(new File(cache, ".lock"), "rw");
             FileLock lock = raf.getChannel().tryLock()) {
            if (lock == null) throw new IOException("这个 Mod 正在准备资源，请稍后重试");

            File runtime = ensureRuntime(ctx);
            Collections.sort(bundles, (a, b) -> rel(root, a).compareTo(rel(root, b)));
            JSONArray readyFiles = new JSONArray();
            int done = 0;
            for (File source : bundles) {
                String relative = rel(root, source);
                String sha = sha256(relative);
                String sourceSha256 = sha256(source);
                File dest = new File(files, sha + ".ab");
                File recordFile = new File(records, sha + ".json");
                JSONObject record = reuse(recordFile, relative, source, sourceSha256, dest);
                if (record == null) {
                    record = convert(runtime, source, dest, relative, sha, sourceSha256, entry.id);
                    writeAtomic(recordFile, record.toString());
                }
                readyFiles.put(record);
                done++;
                Log.i(TAG, "prepared " + done + "/" + bundles.size() + " " + relative);
            }

            JSONObject ready = new JSONObject();
            ready.put("Version", 1);
            ready.put("ModID", entry.id);
            ready.put("Files", readyFiles);
            File readyFile = new File(cache, "ready.json");
            writeAtomic(readyFile, ready.toString());
            Log.i(TAG, "ready: " + entry.title + " files=" + readyFiles.length());
        }
    }

    private static JSONObject convert(File runtime, File source, File dest,
                                      String relative, String sha, String sourceSha256,
                                      String id) throws Exception {
        File resultFile = new File(dest.getPath() + ".result.json");
        if (resultFile.exists() && !resultFile.delete()) throw new IOException("无法清理资源准备结果");

        JSONObject request = new JSONObject();
        request.put("Source", source.getAbsolutePath());
        request.put("Destination", dest.getAbsolutePath());
        request.put("Result", resultFile.getAbsolutePath());

        int rc = NativeBridge.nativeConvert(runtime.getAbsolutePath(),
                request.toString().getBytes("UTF-8"));
        if (!resultFile.isFile()) throw new IOException("资源转换器未返回结果：" + rc);

        JSONObject result = new JSONObject(RuntimeInstaller.readText(resultFile));
        if (rc != 0 || result.has("Error")) {
            throw new IOException("资源转换失败：" + (result.has("Error") ? result.optString("Error") : rc));
        }
        JSONObject report = result.getJSONObject("Report");
        resultFile.delete();

        JSONObject record = new JSONObject();
        record.put("Version", 1);
        record.put("ModID", id);
        record.put("Relative", relative);
        record.put("CacheFile", sha + ".ab");
        record.put("SourceLength", source.length());
        record.put("SourceSha256", sourceSha256);
        record.put("OutputLength", dest.length());
        record.put("Report", report);
        return record;
    }

    private static JSONObject reuse(File recordFile, String relative, File source,
                                    String sourceSha256, File dest) {
        try {
            if (!recordFile.isFile() || !dest.isFile()) return null;
            JSONObject record = new JSONObject(RuntimeInstaller.readText(recordFile));
            if (record.optInt("Version") != 1) return null;
            if (!relative.equals(record.optString("Relative"))) return null;
            if (record.optLong("SourceLength") != source.length()) return null;
            if (!sourceSha256.equals(record.optString("SourceSha256"))) return null;
            if (record.optLong("OutputLength") != dest.length()) return null;
            JSONObject report = record.optJSONObject("Report");
            if (report == null || report.optInt("Version") != 1) return null;
            return record;
        } catch (Exception e) {
            return null;
        }
    }

    /** runtime.zip 里只取转换需要的部分，解到 preparation-runtime/&lt;payload-sha&gt;.complete。 */
    private static File ensureRuntime(Context ctx) throws Exception {
        String stamp;
        try (InputStream in = ctx.getAssets().open("modbridge/runtime.payload")) {
            stamp = new String(readAll(in), "UTF-8").trim();
        }
        File base = new File(ctx.getFilesDir(), "modbridge/preparation-runtime");
        mkdirs(base);
        File complete = new File(base, stamp + ".complete");
        if (complete.isDirectory() && new File(complete, "BundlePrep.dll").isFile()) return complete;

        File pending = new File(base, stamp + ".pending");
        deleteTree(pending, base);
        mkdirs(pending);
        try (ZipInputStream zip = new ZipInputStream(
                new BufferedInputStream(ctx.getAssets().open("modbridge/runtime.zip")))) {
            ZipEntry entry;
            while ((entry = zip.getNextEntry()) != null) {
                String name = entry.getName();
                boolean wanted = name.startsWith("dotnet/")
                        || name.equals("AssetsTools.NET.dll")
                        || name.equals("BundlePrep.dll")
                        || name.equals("BundlePrep.runtimeconfig.json");
                if (!wanted || name.contains("..")) continue;
                File out = new File(pending, name);
                if (entry.isDirectory()) { mkdirs(out); continue; }
                mkdirs(out.getParentFile());
                try (FileOutputStream fos = new FileOutputStream(out)) {
                    byte[] buf = new byte[64 * 1024];
                    int n;
                    while ((n = zip.read(buf)) > 0) fos.write(buf, 0, n);
                }
            }
        }
        deleteTree(complete, base);
        if (!pending.renameTo(complete)) throw new IOException("cannot promote preparation runtime");
        Log.i(TAG, "preparation runtime ready: " + complete);
        return complete;
    }

    private static File findExportRoot(File dir, int depth) {
        if (depth > 6) return null;
        File[] kids = dir.listFiles();
        if (kids == null) return null;
        for (File f : kids)
            if (f.isFile() && f.getName().equalsIgnoreCase("ModExportData.cache")) return dir;
        for (File f : kids)
            if (f.isDirectory() && !f.getName().equals("__MACOSX")) {
                File r = findExportRoot(f, depth + 1);
                if (r != null) return r;
            }
        return null;
    }

    private static void collect(File dir, List<File> out, int depth) {
        if (depth > 12) return;
        File[] kids = dir.listFiles();
        if (kids == null) return;
        for (File f : kids) {
            if (f.isDirectory()) collect(f, out, depth + 1);
            else {
                String n = f.getName().toLowerCase(Locale.ROOT);
                for (String ext : EXT) if (n.endsWith(ext)) { out.add(f); break; }
            }
        }
    }

    private static String rel(File root, File file) {
        return root.toURI().relativize(file.toURI()).getPath();
    }

    private static String sha256(String text) throws Exception {
        byte[] digest = MessageDigest.getInstance("SHA-256").digest(text.getBytes("UTF-8"));
        StringBuilder sb = new StringBuilder(64);
        for (byte b : digest) sb.append(String.format(Locale.ROOT, "%02x", b));
        return sb.toString();
    }

    private static String sha256(File file) throws Exception {
        MessageDigest md = MessageDigest.getInstance("SHA-256");
        try (InputStream in = new BufferedInputStream(new FileInputStream(file))) {
            byte[] buf = new byte[64 * 1024];
            int n;
            while ((n = in.read(buf)) != -1) md.update(buf, 0, n);
        }
        StringBuilder sb = new StringBuilder(64);
        for (byte b : md.digest()) sb.append(String.format(Locale.ROOT, "%02x", b));
        return sb.toString();
    }

    private static void writeAtomic(File target, String text) throws Exception {
        File tmp = new File(target.getPath() + ".tmp");
        try (FileOutputStream fos = new FileOutputStream(tmp)) {
            fos.write(text.getBytes("UTF-8"));
            fos.getFD().sync();
        }
        if (!tmp.renameTo(target)) {
            if (!target.delete() || !tmp.renameTo(target)) throw new IOException("cannot write " + target);
        }
    }

    private static byte[] readAll(InputStream in) throws IOException {
        java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream();
        byte[] buf = new byte[8192];
        int n;
        while ((n = in.read(buf)) > 0) out.write(buf, 0, n);
        return out.toByteArray();
    }

    private static void mkdirs(File dir) throws IOException {
        if (!dir.isDirectory() && !dir.mkdirs()) throw new IOException("cannot create " + dir);
    }

    private static void deleteTree(File file, File root) throws IOException {
        if (!file.exists()) return;
        if (!file.getCanonicalPath().startsWith(root.getCanonicalPath())) throw new IOException("outside root");
        File[] kids = file.listFiles();
        if (kids != null) for (File k : kids) deleteTree(k, root);
        if (!file.delete() && file.exists()) throw new IOException("cannot delete " + file);
    }
}
