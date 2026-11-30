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
    private volatile String filterText = "";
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
        actions2.addView(button("抓取日志", v -> captureLogs()));
        actions2.addView(button("自动排序", v -> autoOrder()));
        root.addView(actions2);

        LinearLayout actions3 = new LinearLayout(this);
        actions3.setOrientation(LinearLayout.HORIZONTAL);
        actions3.setPadding(0, dp(6), 0, 0);
        actions3.addView(button("检测 Mod", v -> detectAll()));
        actions3.addView(button("环境自检", v -> selfCheck()));
        actions3.addView(button("问题总结", v -> showIssueSummary()));
        root.addView(actions3);

        android.widget.EditText filter = new android.widget.EditText(this);
        filter.setHint("搜索 Mod 名称/简介/作者/类型…");
        filter.setTextColor(0xFFD5DBE5);
        filter.setHintTextColor(0xFF667085);
        filter.setTextSize(13f);
        filter.setSingleLine(true);
        filter.setBackgroundColor(0xFF141A22);
        filter.setPadding(dp(10), dp(8), dp(10), dp(8));
        filter.addTextChangedListener(new android.text.TextWatcher() {
            public void beforeTextChanged(CharSequence s, int st, int c, int a) {}
            public void onTextChanged(CharSequence s, int st, int b, int c) { filterText = String.valueOf(s).trim().toLowerCase(java.util.Locale.US); refresh(); }
            public void afterTextChanged(android.text.Editable s) {}
        });
        LinearLayout.LayoutParams flp = new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        flp.topMargin = dp(8);
        root.addView(filter, flp);

        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        list = new LinearLayout(this);
        list.setOrientation(LinearLayout.VERTICAL);
        list.setPadding(0, dp(10), 0, 0);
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
                String ft = filterText == null ? "" : filterText;
                int enabledCount = 0; for (ModRepository.Entry e : entries) if (e.enabled) enabledCount++;
                int shown = 0;
                if (entries.isEmpty()) {
                    status.setText(String.format("仓库 0 项 · ABI %s",
                            Build.SUPPORTED_ABIS.length > 0 ? Build.SUPPORTED_ABIS[0] : "?"));
                    TextView empty = new TextView(this);
                    empty.setText("还没有 Mod。点「导入 zip」选电脑端导出的压缩包，\n或用「导入文件夹」直接选手机上的 Mod 目录。\n\n提示：导入后可用「检测 Mod」自动识别简介、依赖、资源冲突和 M/F 立绘冲突风险。");
                    empty.setTextColor(0xFF667085);
                    empty.setTextSize(13f);
                    empty.setLineSpacing(0f, 1.2f);
                    list.addView(empty);
                    return;
                }

                for (ModRepository.Entry e : entries) {
                    ModProfile prof = profiles.get(e.id);
                    if (!ft.isEmpty()) {
                        String hay = (e.title + " " + (prof != null ? prof.type + " " + prof.author + " " + prof.version + " " + prof.description : "")).toLowerCase(java.util.Locale.US);
                        if (!hay.contains(ft)) continue;
                    }
                    shown++;
                    LinearLayout row = new LinearLayout(this);
                    row.setOrientation(LinearLayout.HORIZONTAL);
                    row.setGravity(Gravity.CENTER_VERTICAL);
                    row.setPadding(0, dp(10), 0, dp(10));

                    TextView name = new TextView(this);
                    String seq = e.order == Integer.MAX_VALUE ? "–" : String.valueOf(e.order + 1);
                    StringBuilder card = new StringBuilder();
                    card.append(e.pinned ? "📌 " : "").append(seq).append(". ").append(e.title);
                    card.append("\n").append(prof != null ? prof.brief() : (e.standard ? "其它" : "非标准包"));
                    card.append(" · ").append(pretty(e.bytes)).append(" · ").append(e.files).append(" 文件");
                    if (e.hasCode) card.append(" · 含C#代码");
                    if (e.hasBundles) card.append(" · 含资源包");
                    if (!e.standard) card.append(" · 非标准包");
                    String desc = prof != null ? prof.description : null;
                    if (desc != null && !desc.trim().isEmpty()) {
                        String d = desc.replaceAll("\\s+", " ").trim();
                        if (d.length() > 72) d = d.substring(0, 72) + "…";
                        card.append("\n简介：").append(d);
                    } else {
                        card.append("\n简介：未识别到 Mod 简介（可在包内放 介绍.txt/description.txt/README.md）");
                    }
                    name.setText(card.toString());
                    name.setTextColor(0xFFD5DBE5);
                    name.setTextSize(13f);
                    name.setLineSpacing(0f, 1.15f);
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
                status.setText(String.format("仓库 %d 项（启用 %d）%s · ABI %s",
                        entries.size(), enabledCount,
                        ft.isEmpty() ? "" : " · 显示 " + shown,
                        Build.SUPPORTED_ABIS.length > 0 ? Build.SUPPORTED_ABIS[0] : "?"));
                if (shown == 0 && !ft.isEmpty()) {
                    TextView empty = new TextView(this);
                    empty.setText("没有匹配的 Mod。可清空搜索词或按名称/作者/简介/类型搜索。");
                    empty.setTextColor(0xFF667085);
                    empty.setTextSize(13f);
                    list.addView(empty);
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

    /** 自动检测：识别类型/简介/依赖/资源冲突/已知风险组合，生成可滚动报告。 */
    private void detectAll() {
        if (busy) return;
        busy = true;
        status.setText("正在检测 Mod…");
        io.execute(() -> {
            try {
                List<ModRepository.Entry> entries = repo.entries();
                Map<String, ModProfile> fresh = new HashMap<>();
                Map<String, List<String>> owners = new HashMap<>();
                StringBuilder report = new StringBuilder();
                StringBuilder conflictsText = new StringBuilder();
                int conflicts = 0;
                int enabled = 0, hasMusi = 0, hasFatury = 0, hasShenshi = 0, heavy = 0;
                for (ModRepository.Entry e : entries) {
                    File root = ModRepository.content(e);
                    ModProfile p = ModProfile.read(root, e.title, e.standard);
                    fresh.put(e.id, p);
                    if (e.enabled) enabled++;
                    for (String dep : p.dependencies) {
                        if (!hasMod(entries, dep)) p.missingDependencies.add(dep);
                    }
                    String low = ((e.title == null ? "" : e.title) + " " + (p.description == null ? "" : p.description)).toLowerCase(java.util.Locale.US);
                    boolean m = low.contains("musi") || low.contains("m框架") || low.contains("m-frame") || hasFileName(root, "MOD_B98Qea.dll");
                    boolean f = hasFileName(root, "Fatury.dll") || low.contains("fatury") || low.contains("f框架");
                    boolean s = low.contains("神识传音") || low.contains("xsmsx1") || hasFileName(root, "MOD_XSMSX1.dll");
                    if (m) hasMusi++; if (f) hasFatury++; if (s) hasShenshi++;
                    if (p.bytes > 200L * 1024 * 1024 || p.files > 800) heavy++;
                    for (String rel : resourcePaths(root, 6000)) {
                        List<String> ls = owners.get(rel);
                        if (ls == null) { ls = new ArrayList<>(); owners.put(rel, ls); }
                        ls.add(e.title);
                    }
                    String intro = p.type + (p.version != null ? " · v" + p.version : "")
                            + (p.author != null ? " · " + p.author : "")
                            + (p.gameVersion != null ? " · 适用 " + p.gameVersion : "")
                            + "\n简介：" + (p.description != null ? p.description : "未识别到 Mod 简介（可放 介绍.txt/description.txt/README.md）")
                            + "\n文件 " + p.files + " · " + pretty(p.bytes)
                            + (p.standard ? "" : " · 非标准包（游戏不会加载）")
                            + "\n依赖：" + (p.dependencies.isEmpty() ? "无" : joinText(p.dependencies))
                            + (p.missingDependencies.isEmpty() ? "" : "\n缺前置：" + joinText(p.missingDependencies))
                            + (m ? "\n特征：检测到 M/MUSI 立绘框架" : "")
                            + (f ? "\n特征：检测到 Fatury/F框架" : "")
                            + (s ? "\n特征：检测到神识传音/大表格类 Mod" : "");
                    try { RuntimeInstaller.writeText(new File(e.dir, "profile.txt"), intro); } catch (Throwable ignore) { }
                    report.append("■ ").append(e.title).append("\n").append(intro).append("\n\n");
                }
                for (Map.Entry<String, List<String>> en : owners.entrySet()) {
                    if (en.getValue().size() < 2) continue;
                    conflicts++;
                    if (conflictsText.length() < 1800) {
                        conflictsText.append("· ").append(en.getKey()).append(" ← ")
                                .append(joinText(en.getValue(), " / ")).append('\n');
                    }
                }
                StringBuilder head = new StringBuilder();
                head.append("已扫描 ").append(entries.size()).append(" 个 Mod，启用 ").append(enabled).append(" 个。\n");
                if (enabled >= 20) head.append("⚠ 启用数量较多：建议先保留核心框架+当前玩法Mod，分批测试，避免启动期内存峰值和补丁冲突叠加。\n");
                if (hasMusi > 0 && hasFatury > 0) head.append("⚠ 检测到 M/MUSI 与 Fatury/F框架同时存在：两者立绘/资源方案可能冲突，建议只保留一个，排查崩溃时二选一测试。\n");
                if (hasShenshi > 0) head.append("⚠ 检测到神识传音/大表格类 Mod：若“用久了崩溃/进不去”，先单独启用它，并关闭其他大表格/大资源 Mod 排查。\n");
                if (heavy > 0) head.append("⚠ 有 ").append(heavy).append(" 个大体积/多文件 Mod：建议减少同时启用数量，优先单独验证。\n");
                if (conflicts == 0) head.append("资源文件冲突：未检测到（仅比对 .ab/.png 等真实资源，.meta/说明文件不算）。\n");
                else head.append("资源文件冲突：").append(conflicts).append(" 条（后加载覆盖先加载）。\n").append(conflictsText);
                head.append("\n—— 详细识别 ——\n\n").append(report);
                final String out = head.toString();
                final int conflictCount = conflicts;
                final int enabledCount = enabled;
                runOnUiThread(() -> {
                    profiles.clear(); profiles.putAll(fresh);
                    status.setText("检测完成：" + entries.size() + " 个 Mod，启用 " + enabledCount
                            + (conflictCount == 0 ? "，无资源冲突" : "，冲突 " + conflictCount + " 条"));
                    showBigText("Mod 检测结果", out);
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

    private void showBigText(String title, String msg) {
        TextView tv = new TextView(this);
        tv.setText(msg == null ? "" : msg);
        tv.setTextColor(0xFFD5DBE5);
        tv.setTextSize(12f);
        tv.setTextIsSelectable(true);
        tv.setPadding(dp(16), dp(8), dp(16), dp(8));
        tv.setLineSpacing(0f, 1.2f);
        ScrollView sv = new ScrollView(this);
        sv.addView(tv, new ScrollView.LayoutParams(ScrollView.LayoutParams.MATCH_PARENT, ScrollView.LayoutParams.WRAP_CONTENT));
        new AlertDialog.Builder(this)
                .setTitle(title)
                .setView(sv)
                .setPositiveButton("知道了", null)
                .setNeutralButton("复制", (d, w) -> AppLog.copyToClipboard(this, msg))
                .show();
    }

    private boolean hasFileName(File root, String name) {
        if (root == null || name == null) return false;
        File[] stack = root.listFiles();
        if (stack == null) return false;
        java.util.ArrayDeque<File> q = new java.util.ArrayDeque<>();
        for (File f : stack) q.add(f);
        int seen = 0;
        while (!q.isEmpty() && seen++ < 4000) {
            File f = q.poll();
            if (f == null) continue;
            if (f.isFile()) {
                if (name.equalsIgnoreCase(f.getName())) return true;
            } else if (f.isDirectory()) {
                String n = f.getName();
                if ("node_modules".equals(n) || ".git".equals(n) || "Workbench".equals(n)) continue;
                File[] kids = f.listFiles();
                if (kids != null) for (File k : kids) q.add(k);
            }
        }
        return false;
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

    private void selfCheck() {
        if (busy) return;
        busy = true;
        status.setText("正在环境自检…");
        io.execute(() -> {
            try {
                StringBuilder sb = new StringBuilder();
                sb.append("【设备/应用】\n");
                sb.append("设备：").append(Build.MANUFACTURER).append(" ").append(Build.MODEL)
                        .append("  API ").append(Build.VERSION.SDK_INT).append("\n");
                sb.append("ABI：").append(Build.SUPPORTED_ABIS.length > 0 ? Build.SUPPORTED_ABIS[0] : "?").append("\n");
                sb.append("应用包：").append(getPackageName()).append("\n");
                try { sb.append("版本：").append(getPackageManager().getPackageInfo(getPackageName(), 0).versionName).append("\n"); } catch (Throwable ignore) {}
                sb.append("\n【原版游戏】\n");
                try {
                    SigCheck.verify(this);
                    android.content.pm.PackageInfo pi = getPackageManager().getPackageInfo(SigCheck.gamePkg, 0);
                    android.content.pm.ApplicationInfo ai = pi.applicationInfo;
                    boolean hasIl2cpp = ai != null && ai.nativeLibraryDir != null && new File(ai.nativeLibraryDir, "libil2cpp.so").isFile();
                    sb.append("包名：").append(SigCheck.gamePkg).append("  版本：").append(SigCheck.gameVer).append("\n");
                    sb.append("libil2cpp：").append(hasIl2cpp ? "有" : "无").append("  签名：已通过/兼容模式\n");
                    if (!hasIl2cpp) sb.append("风险：未找到 libil2cpp.so，无法启动模组化游戏。\n");
                } catch (Throwable t) {
                    sb.append("检测失败：").append(t.getClass().getSimpleName()).append(" ").append(t.getMessage()).append("\n");
                }
                sb.append("\n【登录/隐私组件（方案1）】\n");
                boolean hasPrivacy = hasNative("libggbhprivacy.so");
                boolean hasNotice = hasNative("libggbhnotice.so");
                boolean hasDobby = hasNative("libdobby.so");
                boolean hasLoginClass = hasClass("com.guigugame.modhost.LoginPrivacy");
                sb.append("libggbhprivacy.so：").append(hasPrivacy ? "有" : "缺失").append("\n");
                sb.append("libggbhnotice.so：").append(hasNotice ? "有" : "缺失").append("\n");
                sb.append("libdobby.so：").append(hasDobby ? "有" : "缺失").append("\n");
                sb.append("LoginPrivacy 类：").append(hasLoginClass ? "有" : "缺失").append("\n");
                sb.append("LoginBridge：installed=").append(LoginBridge.isInstalled()).append(" reason=").append(LoginBridge.reason()).append("\n");
                if (!hasPrivacy || !hasLoginClass) {
                    sb.append("结论：登录链路组件不完整，无法保证 TapTap 登录。不能误报为已修复。\n");
                    sb.append("建议：安装包含闭源登录链路的验证包或用 CI 产物验证补齐后的版本。\n");
                } else if (!hasNotice || !hasDobby) {
                    sb.append("结论：核心 LoginPrivacy 已存在，但 notice/dobby 缺失，登录或稳定性仍可能受影响，请以真机验证为准。\n");
                } else {
                    sb.append("结论：登录链路核心组件齐全。若管理器里仍不能登录，请复制日志查看 TapTap/Login/Privacy/WebView 报错。\n");
                }
                sb.append("\n【Mod 概览】\n");
                List<ModRepository.Entry> entries = repo.entries();
                int enabled=0,musi=0,fatury=0,shenshi=0,nostd=0;
                for (ModRepository.Entry e : entries) {
                    if (e.enabled) enabled++;
                    if (!e.standard) nostd++;
                    File root = ModRepository.content(e);
                    ModProfile p = ModProfile.read(root, e.title, e.standard);
                    String low = (e.title+" "+(p.description==null?"":p.description)).toLowerCase(java.util.Locale.US);
                    if (low.contains("musi")||low.contains("m框架")||hasFileName(root,"MOD_B98Qea.dll")) musi++;
                    if (low.contains("fatury")||low.contains("f框架")||hasFileName(root,"Fatury.dll")) fatury++;
                    if (low.contains("神识传音")||low.contains("xsmsx1")||hasFileName(root,"MOD_XSMSX1.dll")) shenshi++;
                }
                sb.append("总数 ").append(entries.size()).append("，启用 ").append(enabled).append("，非标准包 ").append(nostd).append("\n");
                if (musi>0 && fatury>0) sb.append("风险：同时检测到 M/MUSI 与 Fatury/F框架，可能立绘冲突/崩溃，建议二选一。\n");
                if (shenshi>0) sb.append("风险：检测到神识传音/大表格类 Mod，长时间运行可能崩溃，建议单独排查。\n");
                if (enabled>=20) sb.append("风险：启用 Mod 较多，建议分批启用排查。\n");
                final String out = sb.toString();
                runOnUiThread(() -> { status.setText("环境自检完成"); showBigText("环境自检", out); });
            } catch (Throwable t) {
                Log.e(TAG, "selfCheck failed", t);
                runOnUiThread(() -> status.setText("环境自检失败：" + t.getClass().getSimpleName()));
            } finally { busy = false; }
        });
    }

    private void showIssueSummary() {
        if (busy) return;
        busy = true;
        status.setText("正在生成问题总结…");
        io.execute(() -> {
            try {
                List<ModRepository.Entry> entries = repo.entries();
                StringBuilder sb = new StringBuilder();
                int enabled=0,musi=0,fatury=0,shenshi=0,nostd=0,missingDep=0;
                for (ModRepository.Entry e : entries) {
                    if (e.enabled) enabled++;
                    if (!e.standard) nostd++;
                    File root = ModRepository.content(e);
                    ModProfile p = ModProfile.read(root, e.title, e.standard);
                    for (String dep : p.dependencies) if (!hasMod(entries, dep)) missingDep++;
                    String low = (e.title+" "+(p.description==null?"":p.description)).toLowerCase(java.util.Locale.US);
                    if (low.contains("musi")||low.contains("m框架")||hasFileName(root,"MOD_B98Qea.dll")) musi++;
                    if (low.contains("fatury")||low.contains("f框架")||hasFileName(root,"Fatury.dll")) fatury++;
                    if (low.contains("神识传音")||low.contains("xsmsx1")||hasFileName(root,"MOD_XSMSX1.dll")) shenshi++;
                }
                sb.append("【问题总结】\n");
                sb.append("启用 ").append(enabled).append("/").append(entries.size()).append("，非标准包 ").append(nostd).append("，缺前置 ").append(missingDep).append("\n\n");
                if (musi>0 && fatury>0) sb.append("1. M框架与F框架立绘冲突风险：检测到同时存在。建议只保留一个立绘框架，先禁用另一个重启测试。\n\n");
                if (shenshi>0) sb.append("2. 神识传音/大表格 Mod 长时间崩溃风险：建议单独启用神识传音，关闭其它大表格/大资源 Mod，观察是否仍“用久了崩溃”。\n\n");
                if (enabled>=20) sb.append("3. Mod 过多：启用数较多会增加启动期内存峰值、表格补丁和资源冲突概率。建议分批启用，每次5-10个排查。\n\n");
                if (nostd>0) sb.append("4. 非标准包：缺 ModExportData.cache 的包不会被游戏加载。请用电脑端导出标准包或确认来源。\n\n");
                if (missingDep>0) sb.append("5. 缺前置：有 Mod 声明依赖但仓库未找到，请先导入前置框架。\n\n");
                sb.append("【登录问题】\n");
                boolean hasPrivacy = hasNative("libggbhprivacy.so");
                boolean hasLoginClass = hasClass("com.guigugame.modhost.LoginPrivacy");
                if (!hasPrivacy || !hasLoginClass) {
                    sb.append("当前包 TapTap 登录链路不完整（缺 libggbhprivacy.so 或 LoginPrivacy）。管理器内不能登录是阻断问题。\n");
                } else {
                    sb.append("登录链路组件已接入（方案1）。若仍不能登录，请抓取日志并检查 TapTap/Login/Privacy/WebView/ssl 错误；也确认原版游戏在本机可正常登录。\n");
                }
                sb.append("\n【建议操作】\n");
                sb.append("· 崩溃/进不去：先点“自动排序”，再“检测 Mod”，按提示禁用冲突项；必要时只留框架+1个Mod二分排查。\n");
                sb.append("· 识别不到介绍：在 Mod 根目录放 介绍.txt/description.txt/README.md。\n");
                sb.append("· 需要排查启动问题：点“复制日志”，把 ggbh-*.log、hook.log、ModBridge/runtime.log 一起发出。\n");
                final String out = sb.toString();
                runOnUiThread(() -> { status.setText("问题总结已生成"); showBigText("问题总结", out); });
            } catch (Throwable t) {
                Log.e(TAG, "summary failed", t);
                runOnUiThread(() -> status.setText("问题总结失败：" + t.getClass().getSimpleName()));
            } finally { busy = false; }
        });
    }

    private boolean hasNative(String name) {
        try {
            File f = new File(getApplicationInfo().nativeLibraryDir, name);
            if (f.isFile()) return true;
        } catch (Throwable ignore) {}
        return false;
    }

    private boolean hasClass(String name) {
        try { Class.forName(name, false, getClassLoader()); return true; } catch (Throwable ignore) { return false; }
    }


    private static String joinText(java.util.Collection<String> c) { return joinText(c, "、"); }
    private static String joinText(java.util.Collection<String> c, String sep) {
        if (c == null || c.isEmpty()) return "";
        StringBuilder sb = new StringBuilder();
        for (String s : c) {
            if (s == null) continue;
            if (sb.length() > 0) sb.append(sep);
            sb.append(s);
        }
        return sb.toString();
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

    private void captureLogs() {
        if (busy) return;
        busy = true;
        status.setText("正在抓取 logcat…");
        io.execute(() -> {
            try {
                StringBuilder sb = new StringBuilder();
                sb.append(AppLog.dump(this, 350));
                sb.append("\n----- logcat -d (GGBHLoader/Unity/il2cpp/crash/TapTap) -----\n");
                try {
                    Process p = new ProcessBuilder("logcat", "-d", "-v", "threadtime", "*:V").redirectErrorStream(true).start();
                    java.io.BufferedReader br = new java.io.BufferedReader(new java.io.InputStreamReader(p.getInputStream(), "UTF-8"));
                    String line; int n = 0;
                    while ((line = br.readLine()) != null) {
                        String l = line;
                        if (l.contains("GGBHLoader") || l.contains("ggbh") || l.contains("Unity") || l.contains("il2cpp")
                                || l.contains("AndroidRuntime") || l.contains("DEBUG") || l.contains("stack corruption")
                                || l.contains("TapTap") || l.contains("Login") || l.contains("Privacy") || l.contains("taptap")) {
                            sb.append(l).append("\n");
                            if (++n > 600) { sb.append("…logcat 截断…\n"); break; }
                        }
                    }
                    try { p.destroy(); } catch (Throwable ignore) {}
                } catch (Throwable t) {
                    sb.append("(logcat 不可用：").append(t.getClass().getSimpleName()).append(" ").append(t.getMessage()).append(")\n");
                }
                final String out = sb.toString();
                runOnUiThread(() -> { status.setText("日志抓取完成"); showBigText("抓取日志", out); });
            } catch (Throwable t) {
                runOnUiThread(() -> toast("抓取失败：" + t.getMessage()));
            } finally { busy = false; }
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
