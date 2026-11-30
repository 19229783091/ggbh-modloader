package com.ggbh.loader;

import android.app.Activity;
import android.os.Bundle;
import android.util.Log;
import android.view.Gravity;
import android.view.View;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import com.ggbh.loader.analysis.ModInspectReport;
import com.ggbh.loader.analysis.ModProfile;
import com.ggbh.loader.analysis.ModInspector;

import java.io.File;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * 只读体检页：由管理器点某个 Mod 进来，静态分析它的构成、程序集、资源包、加密资源。
 *
 * 设计约束（用户选“只读”）：
 *   - 不改 mod 文件，不解包改写，不激活；
 *   - 报告落盘到仓库条目的 inspect.json，方便下次直接看；
 *   - 分析在后台线程跑，页面先出骨架，避免大 Mod 卡 UI。
 */
public final class InspectActivity extends Activity {
    private static final String TAG = "GGBHLoader";

    private final ExecutorService io = Executors.newSingleThreadExecutor();
    private TextView body;
    private TextView status;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);

        String id = getIntent().getStringExtra("id");
        String title = getIntent().getStringExtra("title");

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(0xFF0B0E13);
        int pad = dp(16);
        root.setPadding(pad, dp(28), pad, pad);

        TextView t = new TextView(this);
        t.setText("Mod 体检");
        t.setTextColor(0xFFEDEFF3);
        t.setTextSize(19f);
        root.addView(t);

        status = new TextView(this);
        status.setText("正在扫描…");
        status.setTextColor(0xFF8FA2B8);
        status.setTextSize(12f);
        status.setPadding(0, dp(4), 0, dp(12));
        root.addView(status);

        // 介绍区：自动识别包内 author/version/介绍/README/distribution 等信息
        TextView intro = new TextView(this);
        intro.setTextColor(0xFF9FB3C8);
        intro.setTextSize(12f);
        intro.setLineSpacing(0f, 1.2f);
        intro.setPadding(0, 0, 0, dp(10));
        ModRepository.Entry entry = findEntry(id);
        ModProfile prof = ModProfile.read(ModRepository.content(entry), title,
                entry == null || entry.standard);
        StringBuilder ib = new StringBuilder();
        ib.append(prof.type);
        if (prof.version != null) ib.append(" · v").append(prof.version);
        if (prof.author != null) ib.append(" · ").append(prof.author);
        if (prof.gameVersion != null) ib.append(" · 适用 ").append(prof.gameVersion);
        ib.append("\n\n");
        if (prof.description != null && !prof.description.trim().isEmpty()) {
            ib.append("【功能介绍】\n").append(prof.description.trim());
        } else {
            ib.append("【功能介绍】\n未识别到 Mod 简介。可在 Mod 根目录或 ModAssets 放 介绍.txt / description.txt / README.md，管理器会自动展示。");
        }
        intro.setText(ib.toString());
        root.addView(intro);

        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        body = new TextView(this);
        body.setTextColor(0xFFD5DBE5);
        body.setTextSize(13f);
        body.setTextIsSelectable(true);
        body.setPadding(0, 0, 0, dp(24));
        scroll.addView(body, new ScrollView.LayoutParams(
                ScrollView.LayoutParams.MATCH_PARENT, ScrollView.LayoutParams.WRAP_CONTENT));
        root.addView(scroll, new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f));

        android.widget.Button back = new android.widget.Button(this);
        back.setText("返回");
        back.setAllCaps(false);
        back.setOnClickListener(v -> finish());
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        blp.gravity = Gravity.END;
        root.addView(back, blp);

        setContentView(root);
        run(id, title);
    }

    private void run(String id, String title) {
        io.execute(() -> {
            File repoRoot = new File(getFilesDir(), "modbridge/repository");
            File dir = id == null ? null : new File(repoRoot, id);
            if (dir == null || !dir.isDirectory()) {
                runOnUiThread(() -> {
                    status.setText("条目不存在");
                    body.setText("仓库里找不到这个条目，可能已经被删除。");
                });
                return;
            }
            try {
                ModRepository repo = new ModRepository(this);
                ModRepository.Entry e = null;
                for (ModRepository.Entry x : repo.entries()) {
                    if (id.equals(x.id)) { e = x; break; }
                }
                if (e == null) {
                    runOnUiThread(() -> {
                        status.setText("条目信息不完整");
                        body.setText("entry.json 读取失败。");
                    });
                    return;
                }
                final ModRepository.Entry fe = e;
                final ModInspectReport report = new ModInspector().inspect(
                        fe.payload != null ? fe.payload : ModRepository.resolvePayload(fe.dir),
                        fe.id, fe.title, fe.standard);
                try {
                    RuntimeInstaller.writeText(new File(fe.dir, "inspect.json"), report.toJson());
                } catch (Throwable inner) {
                    Log.w(TAG, "write inspect.json failed", inner);
                }
                final String text = report.toText();
                runOnUiThread(() -> {
                    status.setText("体检完成 · " + (title != null ? title : fe.title));
                    body.setText(text);
                });
            } catch (Throwable err) {
                Log.e(TAG, "inspect failed", err);
                runOnUiThread(() -> {
                    status.setText("体检失败");
                    body.setText("扫描出错：" + err.getClass().getSimpleName() + "\n"
                            + String.valueOf(err.getMessage()));
                });
            }
        });
    }

    private ModRepository.Entry findEntry(String id) {
        try {
            for (ModRepository.Entry e : new ModRepository(this).entries()) {
                if (e.id.equals(id)) return e;
            }
        } catch (Throwable ignore) { }
        return null;
    }

    private int dp(int v) {
        return Math.round(v * getResources().getDisplayMetrics().density);
    }
}
