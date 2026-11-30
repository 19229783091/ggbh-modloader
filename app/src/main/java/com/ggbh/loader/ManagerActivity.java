package com.ggbh.loader;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.database.Cursor;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.DocumentsContract;
import android.util.Log;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.CompoundButton;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.Switch;
import android.widget.TextView;
import android.widget.Toast;

import com.ggbh.loader.analysis.ModOrderEngine;
import com.ggbh.loader.analysis.ModProfile;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * 纯 Java UI：不依赖 XML，也不依赖任何运行库 —— 这个进程永远不进引擎。
 */
public final class ManagerActivity extends Activity {
    private static final String TAG = "GGBHLoader";
    private static final int REQ_ZIP = 1001;
    private static final int REQ_TREE = 1002;
    private static final String MIME_DIR = DocumentsContract.Document.MIME_TYPE_DIR;

    private final ExecutorService io = Executors.newSingleThreadExecutor();
    private ModRepository repo;
    private LinearLayout list;
    private TextView status;
    private volatile boolean busy;
    /** 每个条目的自我介绍，refresh 时在后台算好。 */
    private final Map<String, ModProfile> profiles = new HashMap<>();

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        repo = new ModRepository(this);
        requestNotifyPermission();

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        // 背景：默认深色渐变；如果 <引擎目录>/bg.png 存在就铺成背景图（不挡内容，压暗一点）
        android.graphics.drawable.Drawable bg = null;
        try {
            File custom = new File(repo == null ? gameRootGuess() : repo.gameRoot, "bg.png");
            if (custom.isFile()) {
                android.graphics.Bitmap bmp = android.graphics.BitmapFactory.decodeFile(custom.getAbsolutePath());
                if (bmp != null) bg = new android.graphics.drawable.BitmapDrawable(getResources(), bmp);
            }
        } catch (Throwable ignore) { }
        if (bg == null) {
            GradientDrawable g = new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,
                    new int[]{ 0xFF111A2B, 0xFF0B0E13, 0xFF07090D });
            bg = g;
        }
        root.setBackground(bg);
        int pad = dp(16);
        root.setPadding(pad, dp(28), pad, pad);

        TextView title = new TextView(this);
        title.setText("鬼谷八荒 · Mod 加载器（优化版）");
        title.setTextColor(0xFFEDEFF3);
        title.setTextSize(19f);
        title.setPadding(0, 0, 0, dp(6));
        root.addView(title);

        status = new TextView(this);
        status.setTextColor(0xFF8FA2B8);
        status.setTextSize(12f);
        status.setPadding(0, 0, 0, dp(14));
        root.addView(status);

        LinearLayout actions = new LinearLayout(this);
        actions.setOrientation(LinearLayout.HORIZONTAL);
        actions.addView(button("导入 zip", v -> pickZip()));
        actions.addView(button("导入文件夹", v -> pickFolder()));
        actions.addView(button("启动游戏", v -> launch()));
        actions.addView(button("停止", v -> stopOwnGame()));
        root.addView(actions);

        LinearLayout actions2 = new LinearLayout(this);
        actions2.setOrientation(LinearLayout.HORIZONTAL);
        actions2.setPadding(0, dp(6), 0, 0);
        actions2.addView(button("查看日志", v -> showLog()));
        actions2.addView(button("复制日志", v -> copyLog()));
        actions2.addView(button("自动排序", v -> autoOrder()));
        root.addView(actions2);

        LinearLayout actions3 = new LinearLayout(this);
        actions3.setOrientation(LinearLayout.HORIZONTAL);
        actions3.setPadding(0, dp(6), 0, 0);
        actions3.addView(button("检测 Mod", v -> detectAll()));
        root.addView(actions3);

        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        list = new LinearLayout(this);
        list.setOrientation(LinearLayout.VERTICAL);
        list.setPadding(0, dp(14), 0, 0);
        scroll.addView(list);
        root.addView(scroll, new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f));

        setContentView(root);
        refresh();
    }

    // ------------------------------------------------------------------- UI

    private Button button(String text, View.OnClickListener l) {
        Button b = new Button(this);
        b.setText(text);
        b.setAllCaps(false);
        b.setTextSize(13f);
        b.setOnClickListener(l);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0,
                LinearLayout.LayoutParams.WRAP_CONTENT, 1f);
        lp.rightMargin = dp(8);
        b.setLayoutParams(lp);
        return b;
    }

    private long lastProgressAt;
    private long lastGuardAt;

    /** 后台线程调用：节流后把进度刷到状态栏（文件名/百分比）。 */
    private void startGuard(String text) {
        try {
            Intent i = new Intent(this, ImportGuardService.class)
                    .setAction(ImportGuardService.ACTION_START)
                    .putExtra(ImportGuardService.EXTRA_TEXT, text);
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) startForegroundService(i);
            else startService(i);
        } catch (Throwable t) { Log.w(TAG, "guard start failed", t); }
    }

    private void updateGuard(String text) {
        try {
            startService(new Intent(this, ImportGuardService.class)
                    .setAction(ImportGuardService.ACTION_UPDATE)
                    .putExtra(ImportGuardService.EXTRA_TEXT, text));
        } catch (Throwable ignore) { }
    }

    private void stopGuard() {
        try {
            startService(new Intent(this, ImportGuardService.class)
                    .setAction(ImportGuardService.ACTION_STOP));
        } catch (Throwable ignore) { }
    }

    private final Handler ticker = new Handler(Looper.getMainLooper());
    private Runnable tickTask;
    private long tickStart;

    /** 卡在「准备资源」这种没有细粒度进度的阶段时，至少让用户看到在动。 */
    private void startTicker(String label) {
        stopTicker();
        tickStart = System.currentTimeMillis();
        tickTask = new Runnable() {
            @Override public void run() {
                long s = (System.currentTimeMillis() - tickStart) / 1000;
                status.setText(label + "…已 " + s + "s");
                ticker.postDelayed(this, 1000);
            }
        };
        ticker.post(tickTask);
    }

    private void stopTicker() {
        if (tickTask != null) ticker.removeCallbacks(tickTask);
        tickTask = null;
    }

    private void updateStatus(String text) {
        runOnUiThread(() -> status.setText(text));
    }

    private File gameRootGuess() {
        File base = getExternalFilesDir(null);
        if (base == null) base = new File(getFilesDir(), "ext");
        return new File(base.getParentFile() == null ? base : base.getParentFile(), "gameconf");
    }

    private void publishProgress(String phase, long done, long total) {
        long now = System.currentTimeMillis();
        boolean finished = total > 0 && done >= total;
        if (!finished && now - lastProgressAt < 250) return;
        lastProgressAt = now;
        String line;
        if (phase.startsWith("复制") || phase.startsWith("下载")) {
            line = phase + "… " + mb(done) + (total > 0 ? " / " + mb(total) : "")
                    + (total > 0 ? "（" + (done * 100 / Math.max(1, total)) + "%）" : "");
        } else {
            line = phase + "… " + done + (total > 0 ? "/" + total : "")
                    + (total > 0 ? "（" + (done * 100 / Math.max(1, total)) + "%）" : "");
        }
        runOnUiThread(() -> status.setText(line));
        if (now - lastGuardAt > 800) {
            lastGuardAt = now;
            updateGuard(line);
        }
    }

    private static String mb(long bytes) {
        if (bytes < 1024) return bytes + "B";
        if (bytes < 1024L * 1024) return String.format(java.util.Locale.ROOT, "%.1fKB", bytes / 1024.0);
        if (bytes < 1024L * 1024 * 1024) return String.format(java.util.Locale.ROOT, "%.1fMB", bytes / 1048576.0);
        return String.format(java.util.Locale.ROOT, "%.2fGB", bytes / 1073741824.0);
    }

    /** Android 13+ 通知权限；不批就退化成没通知栏，导入照样后台跑。 */
    private void requestNotifyPermission() {
        try {
            if (Build.VERSION.SDK_INT >= 33) {
                if (checkSelfPermission("android.permission.POST_NOTIFICATIONS")
                        != android.content.pm.PackageManager.PERMISSION_GRANTED) {
                    requestPermissions(new String[]{"android.permission.POST_NOTIFICATIONS"}, 3001);
                }
            }
        } catch (Throwable ignore) { }
    }

    private void refresh() {
        io.execute(() -> {
            List<ModRepository.Entry> entries = repo.entries();
            Map<String, ModProfile> fresh = new HashMap<>();
            for (ModRepository.Entry e : entries) {
                fresh.put(e.id, ModProfile.read(ModRepository.content(e), e.title, e.standard));
            }
            runOnUiThread(() -> {
                profiles.clear();
                profiles.putAll(fresh);
                list.removeAllViews();
                status.setText(String.format("仓库 %d 项 · 引擎目录 %s · ABI %s",
                        entries.size(),
                        repo.gameRoot.getAbsolutePath(),
                        Build.SUPPORTED_ABIS.length > 0 ? Build.SUPPORTED_ABIS[0] : "?"));

                if (entries.isEmpty()) {
                    TextView empty = new TextView(this);
                    empty.setText("还没有 Mod。点「导入 zip」选电脑端导出的压缩包，\n或用「导入文件夹」直接选手机上的 Mod 目录。");
                    empty.setTextColor(0xFF667085);
                    empty.setTextSize(13f);
                    list.addView(empty);
                    return;
                }

                for (ModRepository.Entry e : entries) {
                    LinearLayout row = new LinearLayout(this);
                    row.setOrientation(LinearLayout.HORIZONTAL);
                    row.setGravity(Gravity.CENTER_VERTICAL);
                    row.setPadding(0, dp(10), 0, dp(10));

                    TextView name = new TextView(this);
                    String seq = e.order == Integer.MAX_VALUE ? "–" : String.valueOf(e.order + 1);
                    ModProfile prof = profiles.get(e.id);
                    name.setText((e.pinned ? "📌 " : "") + seq + ". " + e.title
                            + "\n" + pretty(e.bytes) + " · " + e.files + " 文件"
                            + (prof != null ? " · " + prof.brief() : "")
                            + (e.hasCode ? " · 含 C# 代码" : "")
                            + (e.hasBundles ? " · 含资源包" : "")
                            + (e.standard ? "" : " · 非标准包"));
                    name.setTextColor(0xFFD5DBE5);
                    name.setTextSize(13f);
                    row.addView(name, new LinearLayout.LayoutParams(0,
                            LinearLayout.LayoutParams.WRAP_CONTENT, 1f));

                    Switch sw = new Switch(this);
                    sw.setChecked(e.enabled);
                    sw.setOnCheckedChangeListener((CompoundButton b, boolean on) -> io.execute(() -> {
                        try {
                            repo.setEnabled(e, on);
                            runOnUiThread(() -> status.setText(on ? "已启用：" + e.title : "已停用：" + e.title));
                        } catch (Throwable t) { toast("写入失败：" + t.getMessage()); }
                    }));
                    row.addView(sw);

                    // 换版本必须先能删旧条目，否则同名 Mod 只能靠手动清目录。
                    Button del = new Button(this);
                    del.setText("删除");
                    del.setAllCaps(false);
                    del.setTextSize(11f);
                    del.setMinWidth(0);
                    del.setMinimumWidth(0);
                    del.setPadding(dp(8), 0, dp(8), 0);
                    del.setOnClickListener(v -> confirmRemove(e));
                    LinearLayout.LayoutParams dlp = new LinearLayout.LayoutParams(
                            LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
                    dlp.leftMargin = dp(4);
                    row.addView(del, dlp);

                    GradientDrawable bg = new GradientDrawable();
                    bg.setColor(0xFF141A22);
                    bg.setCornerRadius(dp(10));
                    row.setBackground(bg);
                    row.setPadding(dp(12), dp(4), dp(12), dp(4));
                    row.setOnClickListener(v -> showRowMenu(e));

                    LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                            LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
                    lp.bottomMargin = dp(8);
                    list.addView(row, lp);
                }
            });
        });
    }

    // --------------------------------------------------------------- actions

    /** 行菜单：体检、上移、下移、钉住。放对话框里，避免每行挤五个按钮。 */
    private void showRowMenu(ModRepository.Entry e) {
        final String pinLabel = e.pinned ? "取消钉住" : "钉住（自动排序不动它）";
        final String[] items = {"体检（只读）", "上移", "下移", pinLabel};
        new AlertDialog.Builder(this)
                .setTitle(e.title)
                .setItems(items, (d, which) -> {
                    switch (which) {
                        case 0: openInspect(e); break;
                        case 1: move(e, -1); break;
                        case 2: move(e, +1); break;
                        default: togglePin(e); break;
                    }
                })
                .setNegativeButton("关闭", null)
                .show();
    }

    private void openInspect(ModRepository.Entry e) {
        Intent i = new Intent(this, InspectActivity.class);
        i.putExtra("id", e.id);
        i.putExtra("title", e.title);
        startActivity(i);
    }

    private void move(ModRepository.Entry e, int delta) {
        if (busy) return;
        busy = true;
        io.execute(() -> {
            try {
                List<ModRepository.Entry> entries = repo.entries();
                int i = -1;
                for (int k = 0; k < entries.size(); k++) if (entries.get(k).id.equals(e.id)) { i = k; break; }
                if (i < 0) return;
                int j = i + delta;
                if (j < 0 || j >= entries.size()) return;
                ModRepository.Entry other = entries.get(j);
                entries.set(i, other);
                entries.set(j, e);
                repo.applyOrder(entries);
                runOnUiThread(() -> { refresh(); });
            } catch (Throwable t) {
                toast("移动失败：" + t.getMessage());
            } finally {
                busy = false;
            }
        });
    }

    private void togglePin(ModRepository.Entry e) {
        io.execute(() -> {
            try {
                repo.setPinned(e, !e.pinned);
                runOnUiThread(() -> {
                    toast(e.pinned ? "已取消钉住" : "已钉住");
                    refresh();
                });
            } catch (Throwable t) {
                toast("写入失败：" + t.getMessage());
            }
        });
    }

    /**
     * 自动排序：框架/核心补丁/数据表/资源分层，显式依赖做拓扑排序，钉住的条目不动。
     * 结果写回每个条目的 order 字段。
     */
    private void autoOrder() {
        if (busy) return;
        busy = true;
        status.setText("正在计算顺序…");
        io.execute(() -> {
            try {
                List<ModRepository.Entry> entries = repo.entries();
                List<ModOrderEngine.EntryRef> refs = new ArrayList<>();
                java.util.Map<String, ModRepository.Entry> back = new java.util.HashMap<>();
                for (ModRepository.Entry e : entries) {
                    ModOrderEngine.EntryRef r = new ModOrderEngine.EntryRef();
                    r.id = e.id;
                    r.title = e.title;
                    r.pinned = e.pinned;
                    r.order = e.order == Integer.MAX_VALUE ? -1 : e.order;
                    r.payload = ModRepository.content(e);
                    r.tag = e;
                    refs.add(r);
                    back.put(e.id, e);
                }
                ModOrderEngine.Plan plan = ModOrderEngine.plan(refs);
                List<ModRepository.Entry> ordered = new ArrayList<>();
                for (ModOrderEngine.EntryRef r : plan.ordered) {
                    ModRepository.Entry e = back.get(r.id);
                    if (e != null) ordered.add(e);
                }
                repo.applyOrder(ordered);
                final String msg = plan.errors.isEmpty()
                        ? "已重排 " + ordered.size() + " 项"
                        : "已重排，但有冲突：" + plan.errors.get(0);
                runOnUiThread(() -> {
                    status.setText(msg);
                    toast(msg);
                    refresh();
                });
            } catch (Throwable t) {
                Log.e(TAG, "auto order failed", t);
                runOnUiThread(() -> status.setText("排序失败：" + t.getMessage()));
            } finally {
                busy = false;
            }
        });
    }

    private void pickFolder() {
        Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT_TREE);
        i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        startActivityForResult(i, REQ_TREE);
    }

    private void pickZip() {
        Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        i.addCategory(Intent.CATEGORY_OPENABLE);
        i.setType("*/*");
        i.putExtra(Intent.EXTRA_MIME_TYPES, new String[]{
                "application/zip", "application/x-zip-compressed", "application/octet-stream"});
        startActivityForResult(i, REQ_ZIP);
    }

    /** 用压缩包在文件管理器里的显示名当标题，避免列表里出现 import-&lt;nanoTime&gt;。 */
    private String displayName(Uri uri) {
        try (android.database.Cursor c = getContentResolver().query(uri, null, null, null, null)) {
            if (c != null && c.moveToFirst()) {
                int idx = c.getColumnIndex(android.provider.OpenableColumns.DISPLAY_NAME);
                if (idx >= 0) {
                    String name = c.getString(idx);
                    if (name != null && !name.trim().isEmpty()) return stripZipSuffix(name.trim());
                }
            }
        } catch (Throwable ignore) { }
        String last = uri.getLastPathSegment();
        return stripZipSuffix(last != null ? last : "mod");
    }

    private static String stripZipSuffix(String name) {
        return name.toLowerCase(java.util.Locale.ROOT).endsWith(".zip")
                ? name.substring(0, name.length() - 4) : name;
    }

    @Override protected void onActivityResult(int req, int res, Intent data) {
        super.onActivityResult(req, res, data);
        if (res != RESULT_OK || data == null || data.getData() == null) return;
        Uri uri = data.getData();
        if (req == REQ_TREE) { importTree(uri); return; }
        if (req != REQ_ZIP) return;
        if (busy) { toast("上一个任务还没结束"); return; }
        busy = true;
        status.setText("已转到后台导入（可切出去，进度看通知栏）");
        startGuard("正在导入 Mod…");
        startTicker("正在导入");
        io.execute(() -> {
            try {
                updateStatus("正在解压…");
                ModRepository.Entry imported = repo.importZip(this, uri, displayName(uri),
                        this::publishProgress);
                startTicker("正在转换资源");
                BundlePreparer.prepare(this, imported);
                runOnUiThread(() -> { stopTicker(); status.setText("导入完成"); refresh(); });
            } catch (Throwable t) {
                Log.e(TAG, "import failed", t);
                runOnUiThread(() -> stopTicker());
                toast("导入失败：" + t);
            } finally {
                busy = false;
                stopGuard();
            }
        });
    }


    // ----------------------------------------------------- 从目录导入

    /** 把 SAF 选中的目录整棵拷进私有缓存，再走与 zip 相同的导入流程。 */
    private void importTree(Uri tree) {
        if (busy) { toast("上一个任务还没结束"); return; }
        busy = true;
        status.setText("已转到后台导入（可切出去，进度看通知栏）");
        startGuard("正在从文件夹导入…");
        startTicker("正在导入");
        io.execute(() -> {
            File tmp = repo.newStaging();
            try {
                RuntimeInstaller.mkdirs(tmp);
                String name = treeName(tree);
                int n = copyDir(tree, DocumentsContract.getTreeDocumentId(tree), tmp, 0);
                if (n == 0) throw new IOException("文件夹里没有文件");
                updateStatus("正在整理文件…");
                ModRepository.Entry e = repo.importStaged(tmp, name, this::publishProgress);
                startTicker("正在转换资源");
                BundlePreparer.prepare(this, e);
                runOnUiThread(() -> {
                    status.setText(e.standard
                            ? "导入完成（" + n + " 个文件）"
                            : "已导入（非标准包：缺少 ModExportData.cache，游戏不会加载它）");
                    refresh();
                });
                if (!e.standard) toast("非标准包已收下，但不能激活");
            } catch (Throwable t) {
                Log.e(TAG, "folder import failed", t);
                String msg = t.getMessage() == null ? t.toString() : t.getMessage();
                toast("导入失败：" + msg);
            } finally {
                try { RuntimeInstaller.deleteTree(tmp, tmp.getParentFile()); } catch (Exception ignore) { }
                runOnUiThread(() -> stopTicker());
                busy = false;
                stopGuard();
            }
        });
    }

    private String treeName(Uri tree) {
        try (Cursor c = getContentResolver().query(tree, null, null, null, null)) {
            if (c != null && c.moveToFirst()) {
                int i = c.getColumnIndex(android.provider.OpenableColumns.DISPLAY_NAME);
                if (i >= 0) {
                    String s = c.getString(i);
                    if (s != null && !s.trim().isEmpty()) return s.trim();
                }
            }
        } catch (Throwable ignore) { }
        String id = DocumentsContract.getTreeDocumentId(tree);
        int p = id.indexOf(':');
        String path = p >= 0 ? id.substring(p + 1) : id;
        int slash = path.lastIndexOf('/');
        return slash >= 0 ? path.substring(slash + 1) : path;
    }

    private int copyDirCount = 0;

    private int copyDir(Uri tree, String docId, File dst, int depth) throws Exception {
        if (depth > 12) return 0;
        int count = 0;
        Uri children = DocumentsContract.buildChildDocumentsUriUsingTree(tree, docId);
        String[] cols = {
                DocumentsContract.Document.COLUMN_DOCUMENT_ID,
                DocumentsContract.Document.COLUMN_DISPLAY_NAME,
                DocumentsContract.Document.COLUMN_MIME_TYPE};
        try (Cursor c = getContentResolver().query(children, cols, null, null, null)) {
            if (c == null) return 0;
            while (c.moveToNext()) {
                String id = c.getString(0);
                String name = safeName(c.getString(1));
                String mime = c.getString(2);
                Uri child = DocumentsContract.buildDocumentUriUsingTree(tree, id);
                if (MIME_DIR.equals(mime)) {
                    File sub = new File(dst, name);
                    RuntimeInstaller.mkdirs(sub);
                    count += copyDir(tree, id, sub, depth + 1);
                } else {
                    File f = new File(dst, name);
                    RuntimeInstaller.mkdirs(f.getParentFile());
                    try (InputStream in = getContentResolver().openInputStream(child);
                         OutputStream out = new FileOutputStream(f)) {
                        if (in == null) throw new IOException("无法读取 " + name);
                        byte[] buf = new byte[64 * 1024];
                        int n;
                        while ((n = in.read(buf)) > 0) out.write(buf, 0, n);
                    }
                    count++;
                    copyDirCount++;
                    if (copyDirCount % 20 == 0) publishProgress("复制文件", copyDirCount, -1);
                }
            }
        }
        return count;
    }

    private static String safeName(String raw) {
        if (raw == null) return "item";
        String s = raw.replace('/', '_').replace('\\', '_').trim();
        if (s.isEmpty() || s.equals(".") || s.equals("..")) return "item";
        return s;
    }

    private void launch() {
        if (Build.SUPPORTED_ABIS.length == 0 || !"arm64-v8a".equals(Build.SUPPORTED_ABIS[0])) {
            toast("Mod 运行时需要 arm64-v8a 设备");
            return;
        }
        if (busy) { toast("正在忙"); return; }
        busy = true;
        status.setText("正在预检引擎…");

        // 预检在 :modmanager 里做，失败就直接显示原因，不用等 :game 崩
        io.execute(() -> {
            try {
                SigCheck.verify(this);
            } catch (Throwable t) {
                Diag.d(this, "preflight failed", t);
                busy = false;
                runOnUiThread(() -> {
                    status.setText("预检失败：" + t.getMessage());
                    new AlertDialog.Builder(this)
                            .setTitle("找不到可用的引擎")
                            .setMessage(t.getMessage() + "\n\n" + describePackages())
                            .setPositiveButton("知道了", null)
                            .show();
                });
                return;
            }

            runOnUiThread(() -> status.setText("引擎: " + SigCheck.gamePkg + " " + SigCheck.gameVer
                    + "\n证书: " + SigCheck.gameCert));

            try {
                Diag.d(this, "preflight ok pkg=" + SigCheck.gamePkg + " ver=" + SigCheck.gameVer
                        + " cert=" + SigCheck.gameCert, null);
                for (ModRepository.Entry e : repo.entries()) {
                    if (e.enabled && e.hasBundles) {
                        runOnUiThread(() -> status.setText("正在准备资源：" + e.title));
                        BundlePreparer.prepare(this, e);
                    }
                }
                repo.activate();
                runOnUiThread(() -> {
                    status.setText("已激活，启动引擎");
                    busy = false;
                    startActivity(new Intent(this, HostActivity.class));
                });
            } catch (Throwable t) {
                Log.e(TAG, "activate failed", t);
                toast("激活失败：" + t.getMessage());
                busy = false;
            }
        });
    }

    /** 预检失败时把所有含 il2cpp 的候选包列出来，方便判断为什么没选中。 */
    private String describePackages() {
        StringBuilder sb = new StringBuilder("已安装的候选：\n");
        boolean any = false;
        for (android.content.pm.PackageInfo pi : getPackageManager().getInstalledPackages(0)) {
            android.content.pm.ApplicationInfo ai = pi.applicationInfo;
            if (ai == null || ai.nativeLibraryDir == null) continue;
            if (!new File(ai.nativeLibraryDir, "libil2cpp.so").isFile()) continue;
            String label;
            try { label = String.valueOf(getPackageManager().getApplicationLabel(ai)); } catch (Throwable t) { label = "?"; }
            sb.append("  ").append(pi.packageName).append("  ").append(pi.versionName)
              .append("  ").append(label).append('\n');
            any = true;
        }
        if (!any) sb.append("  (没有任何带 libil2cpp.so 的应用 —— 原版客户端可能没装)\n");
        return sb.toString();
    }

    /** 自动检测：识别每个 Mod 的类型/作者/版本/简介，检查依赖与资源冲突，写 profile.txt 并展示。 */
    private void detectAll() {
        if (busy) return;
        busy = true;
        status.setText("正在检测 Mod…");
        io.execute(() -> {
            try {
                List<ModRepository.Entry> entries = repo.entries();
                Map<String, ModProfile> fresh = new HashMap<>();
                Map<String, List<String>> owners = new HashMap<>();   // 相对路径 -> 拥有者标题
                StringBuilder report = new StringBuilder();
                int conflicts = 0;
                for (ModRepository.Entry e : entries) {
                    File root = ModRepository.content(e);
                    ModProfile p = ModProfile.read(root, e.title, e.standard);
                    fresh.put(e.id, p);
                    for (String dep : p.dependencies) {
                        if (!hasMod(entries, dep)) p.missingDependencies.add(dep);
                    }
                    // 资源冲突：同一相对路径被多个 Mod 提供，后加载者会覆盖前者
                    for (String rel : resourcePaths(root, 6000)) {
                        List<String> ls = owners.get(rel);
                        if (ls == null) { ls = new ArrayList<>(); owners.put(rel, ls); }
                        ls.add(e.title);
                    }
                    String intro = p.type + (p.version != null ? " · v" + p.version : "")
                            + (p.author != null ? " · " + p.author : "")
                            + (p.gameVersion != null ? " · 适用 " + p.gameVersion : "")
                            + "\n" + (p.description != null ? p.description : "（包里没有介绍文件）")
                            + "\n文件 " + p.files + " · " + pretty(p.bytes)
                            + (p.standard ? "" : " · 非标准包（游戏不会加载）")
                            + "\n依赖：" + (p.dependencies.isEmpty() ? "无" : String.join("、", p.dependencies))
                            + (p.missingDependencies.isEmpty() ? "" : "\n缺前置：" + String.join("、", p.missingDependencies));
                    try {
                        RuntimeInstaller.writeText(new File(e.dir, "profile.txt"), intro);
                    } catch (Throwable ignore) { }
                    report.append("■ ").append(e.title).append("\n").append(intro).append("\n\n");
                }
                StringBuilder ex = new StringBuilder();
            if (conflicts > 0) ex.append("（只比对 .ab/.png 等真实资源文件，unity 导出的 .meta 包装文件与说明文件不算冲突）\n");
                for (Map.Entry<String, List<String>> en : owners.entrySet()) {
                    if (en.getValue().size() < 2) continue;
                    conflicts++;
                    if (ex.length() < 900) {
                        ex.append("· ").append(en.getKey()).append(" ← ")
                          .append(String.join(" / ", en.getValue())).append('\n');
                    }
                }
                String text;
                if (conflicts == 0) {
                    text = "没有检测到资源冲突。\n\n" + report;
                } else {
                    text = "资源冲突 " + conflicts + " 条（后加载的会覆盖先加载的）：\n" + ex + "\n" + report;
                }
                final String out = text;
                final int conflictCount = conflicts;
                runOnUiThread(() -> {
                    profiles.clear();
                    profiles.putAll(fresh);
                    status.setText("检测完成：" + entries.size() + " 个 Mod"
                            + (conflictCount == 0 ? "，无资源冲突" : "，冲突 " + conflictCount + " 条"));
                    new AlertDialog.Builder(this)
                            .setTitle("Mod 检测结果")
                            .setMessage(out.length() > 20000 ? out.substring(0, 20000) + "\n…" : out)
                            .setPositiveButton("知道了", null)
                            .show();
                    refresh();
                });
            } catch (Throwable t) {
                Log.e(TAG, "detect failed", t);
                runOnUiThread(() -> status.setText("检测失败：" + t.getClass().getSimpleName()));
            } finally {
                busy = false;
            }
        });
    }

    /** 一个 Mod 提供的资源相对路径（ModRes/ModAssets/ModExcel 下），用于冲突检测。 */
    private List<String> resourcePaths(File root, int limit) {
        List<String> out = new ArrayList<>();
        if (root == null) return out;
        for (String sub : new String[]{ "ModRes", "ModAssets", "ModExcel" }) {
            collectPaths(new File(root, sub), sub, out, limit);
            if (out.size() >= limit) break;
        }
        return out;
    }

    private void collectPaths(File dir, String prefix, List<String> out, int limit) {
        if (dir == null || !dir.isDirectory() || out.size() >= limit) return;
        File[] kids = dir.listFiles();
        if (kids == null) return;
        for (File k : kids) {
            if (out.size() >= limit) return;
            String rel = prefix + "/" + k.getName();
            if (k.isDirectory()) collectPaths(k, rel, out, limit);
            else if (isRealResource(k.getName())) out.add(rel);
        }
    }

    /** 只有这些扩展名才算「资源冲突」：.meta 包装文件、说明 txt、Excel 数据都不算。 */
    private static boolean isRealResource(String name) {
        String n = name.toLowerCase(java.util.Locale.ROOT);
        if (n.endsWith(".meta")) return false;
        for (String ext : new String[]{ ".ab", ".bundle", ".unity3d", ".png", ".jpg", ".asset", ".prefab",
                ".mat", ".shader", ".controller", ".anim", ".mp3", ".wav", ".ogg", ".mp4", ".ttf", ".otf" }) {
            if (n.endsWith(ext)) return true;
        }
        return false;
    }

    private boolean hasMod(List<ModRepository.Entry> entries, String name) {
        String n = name.toLowerCase(java.util.Locale.US);
        for (ModRepository.Entry e : entries) {
            String t = String.valueOf(e.title).toLowerCase(java.util.Locale.US);
            if (t.equals(n) || t.contains(n) || e.id.equalsIgnoreCase(name)) return true;
        }
        return false;
    }

    /** 删除前二次确认：仓库条目和已激活目录会一起清掉。 */
    private void confirmRemove(ModRepository.Entry e) {
        if (busy) { toast("正在忙"); return; }
        String shortId = e.id.length() > 8 ? e.id.substring(0, 8) + "…" : e.id;
        new AlertDialog.Builder(this)
                .setTitle("删除 Mod")
                .setMessage(e.title + "\n\n会移除仓库条目和已激活的 MB_" + shortId
                        + " 目录，不可撤销。")
                .setPositiveButton("删除", (d, w) -> io.execute(() -> {
                    try {
                        repo.remove(e);
                        runOnUiThread(() -> { status.setText("已删除：" + e.title); refresh(); });
                    } catch (Throwable t) {
                        Log.e(TAG, "remove failed", t);
                        toast("删除失败：" + t.getMessage());
                    }
                }))
                .setNegativeButton("取消", null)
                .show();
    }

    private void showLog() {
        status.setText("正在读取日志…");
        io.execute(() -> {
            String text = AppLog.dump(this, 600);
            runOnUiThread(() -> {
                status.setText("日志 " + text.length() + " 字符");
                TextView tv = new TextView(this);
                tv.setText(text);
                tv.setTextSize(8.5f);
                tv.setTextIsSelectable(true);
                tv.setTypeface(Typeface.MONOSPACE);
                tv.setPadding(dp(10), dp(10), dp(10), dp(10));

                ScrollView sv = new ScrollView(this);
                sv.addView(tv);

                new AlertDialog.Builder(this)
                        .setTitle("运行日志")
                        .setView(sv)
                        .setPositiveButton("复制", (d, w) -> {
                            AppLog.copyToClipboard(this, text);
                            toast("已复制到剪贴板");
                        })
                        .setNeutralButton("清空", (d, w) -> {
                            File f = AppLog.currentFile();
                            if (f != null) f.delete();
                            toast("已删除本次日志文件");
                        })
                        .setNegativeButton("关闭", null)
                        .show();
            });
        });
    }

    private void copyLog() {
        io.execute(() -> {
            String text = AppLog.dump(this, 600);
            AppLog.copyToClipboard(this, text);
            toast("日志已复制（" + text.length() + " 字符）");
        });
    }

    private void stopOwnGame() {
        io.execute(() -> {
            File pidFile = new File(getFilesDir(), "modbridge/game.pid");
            if (!pidFile.isFile()) { toast("没有正在运行的游戏进程"); return; }
            try {
                int pid = Integer.parseInt(RuntimeInstaller.readText(pidFile).trim());
                String cmd = RuntimeInstaller.readText(new File("/proc/" + pid + "/cmdline")).trim();
                if (!cmd.equals(getPackageName() + ":game")) { toast("进程记录已失效"); return; }
                android.os.Process.killProcess(pid);
                runOnUiThread(() -> status.setText("已停止引擎进程 " + pid));
            } catch (Throwable t) {
                toast("停止失败：" + t.getMessage());
            }
        });
    }

    private void showNotice() {
        new AlertDialog.Builder(this)
                .setTitle("说明")
                .setMessage("本工具为自建实验版：只与原版客户端配合工作，不涉及账号与支付逻辑；"
                        + "Mod 代码在游戏进程内以托管运行时加载，出问题请先停用全部 Mod 再定位。")
                .setPositiveButton("知道了", null)
                .show();
    }

    private void toast(String s) {
        runOnUiThread(() -> Toast.makeText(this, s, Toast.LENGTH_SHORT).show());
    }

    private String pretty(long bytes) {
        if (bytes >= 1 << 20) return String.format("%.1f MB", bytes / 1048576.0);
        if (bytes >= 1 << 10) return String.format("%.1f KB", bytes / 1024.0);
        return bytes + " B";
    }

    private int dp(float v) {
        return Math.round(v * getResources().getDisplayMetrics().density);
    }
}
