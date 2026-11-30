package com.ggbh.loader.analysis;

import java.io.File;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Date;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;

/**
 * Mod 静态体检：遍历目录 → 统计构成 → 抽样探包 → 探程序集 → 探加密资源 → 汇总。
 *
 * 全部只读：不改 mod 文件、不激活、不启动游戏。单次最多读几百 KB 的头部。
 */
public final class ModInspector {
    private static final int MAX_FILES = 60000;
    private static final int MAX_DEPTH = 14;
    private static final int MAX_DLL = 40;
    private static final int MAX_BUNDLE_SAMPLE = 40;
    private static final int MAX_ASSERT = 6;

    private static final List<String> INTERESTING = Arrays.asList(
            ".dll", ".ab", ".bin", ".json", ".png", ".prefab", ".asset", ".txt", ".controller", ".cache", ".csv");

    public ModInspectReport inspect(File root, String id, String title, boolean standard) {
        ModInspectReport r = new ModInspectReport();
        r.id = id == null ? "" : id;
        r.title = title == null ? "" : title;
        r.standard = standard;
        r.generatedAt = new SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.US).format(new Date());

        List<File> dlls = new ArrayList<>();
        List<File> bundles = new ArrayList<>();
        List<File> asserts = new ArrayList<>();
        Set<String> bundleVersions = r.bundleVersions;
        boolean[] truncated = {false};

        walk(root, 0, r, dlls, bundles, asserts, truncated);

        r.dlls.clear();
        int dllCount = 0;
        for (File f : dlls) {
            if (dllCount++ >= MAX_DLL) { r.warnings.add("程序集太多，只体检了前 " + MAX_DLL + " 个"); break; }
            PeMetadataProbe.Result p = PeMetadataProbe.probe(f);
            ModInspectReport.DllFinding d = new ModInspectReport.DllFinding();
            d.path = rel(root, f);
            d.error = p.error;
            d.clr = p.clr;
            d.machine = p.machine;
            d.strings = p.stringCount;
            d.harmony = p.usesHarmony;
            d.apiHits.addAll(p.gameApiHits);
            r.apiRefs.addAll(p.gameApiHits);
            r.dlls.add(d);
        }

        int sampled = 0;
        for (File f : bundles) {
            if (sampled++ >= MAX_BUNDLE_SAMPLE) break;
            BundleProbe.Result b = BundleProbe.probe(f);
            bundleVersions.addAll(b.versions);
        }

        int assertSeen = 0;
        for (File f : asserts) {
            if (assertSeen++ >= MAX_ASSERT) { r.warnings.add("加密资源太多，只试解了前 " + MAX_ASSERT + " 个"); break; }
            CryptoProbe.Result c = CryptoProbe.probe(f);
            ModInspectReport.AssertFinding a = new ModInspectReport.AssertFinding();
            a.path = rel(root, f);
            a.decrypted = c.decrypted;
            a.profile = c.profile;
            a.magic = c.magic;
            a.error = c.error;
            r.asserts.add(a);
        }

        // 结论与告警
        boolean anyDecryptFail = false;
        for (ModInspectReport.AssertFinding a : r.asserts) {
            if (!a.decrypted) anyDecryptFail = true;
        }
        boolean anyHarmony = false;
        for (ModInspectReport.DllFinding d : r.dlls) {
            if (d.harmony) anyHarmony = true;
        }
        r.risk = CompatCatalog.riskLevel(r.apiRefs.size(), anyHarmony, anyDecryptFail);
        r.riskText = CompatCatalog.riskText(r.risk);

        if (!r.standard) r.warnings.add("非标准包：缺少 ModExportData.cache，管理器不会允许激活；内容仍可体检。");
        if (truncated[0]) r.warnings.add("文件数超过 " + MAX_FILES + "，统计已截断。");
        if (anyDecryptFail) r.warnings.add("有加密资源解不开：assert*.bin 的 key 可能已随游戏版本变化，激活后可能不生效。");
        for (String v : bundleVersions) {
            if (!v.startsWith("2020.3")) {
                r.warnings.add("资源包出包版本 " + v + "，与当前引擎 " + CompatCatalog.ENGINE_VERSION + " 不完全一致；同小版本通常可读。");
                break;
            }
        }
        if (r.apiRefs.size() >= 8) {
            r.warnings.add("这个 Mod 引用了 " + r.apiRefs.size() + " 个游戏接口，属于深度耦合，换版本时优先复查它。");
        }
        return r;
    }

    private void walk(File dir, int depth, ModInspectReport r, List<File> dlls, List<File> bundles,
                      List<File> asserts, boolean[] truncated) {
        if (dir == null || depth > MAX_DEPTH) return;
        File[] kids = dir.listFiles();
        if (kids == null) return;
        for (File f : kids) {
            if (r.fileCount >= MAX_FILES) { truncated[0] = true; return; }
            if (f.isDirectory()) {
                walk(f, depth + 1, r, dlls, bundles, asserts, truncated);
                continue;
            }
            r.fileCount++;
            r.bytes += f.length();
            String name = f.getName().toLowerCase(Locale.US);
            String ext = ext(name);
            if (INTERESTING.contains(ext)) {
                Integer n = r.counts.get(ext);
                r.counts.put(ext, n == null ? 1 : n + 1);
            }
            if (ext.equals(".dll")) dlls.add(f);
            else if (ext.equals(".ab")) { bundles.add(f); r.bundleCount++; }
            else if (name.startsWith("assert") && name.endsWith(".bin")) asserts.add(f);
        }
    }

    private static String ext(String name) {
        int i = name.lastIndexOf('.');
        return i < 0 ? "" : name.substring(i);
    }

    private static String rel(File root, File f) {
        String a = root.getAbsolutePath();
        String b = f.getAbsolutePath();
        if (b.startsWith(a)) {
            String s = b.substring(a.length());
            return s.startsWith(File.separator) ? s.substring(1) : s;
        }
        return f.getName();
    }
}
