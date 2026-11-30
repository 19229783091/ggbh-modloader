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
        if (truncated[0]) r.warnings.add("文件数量超过上限 " + MAX_FILES + "，已截断；报告不是完整视图。");
        for (ModInspectReport.AssertFinding a : r.asserts) {
            if (!a.decrypted) r.warnings.add("加密资源未识别：" + a.path + "；可能用了新密钥，体检只能到这一步。");
        }
        if (r.bundleVersions.size() > 1) {
            r.warnings.add("同一个 Mod 里出现多个 Unity 出包版本：" + r.bundleVersions + "；不一定有问题，但先记一笔。");
        }
        for (String v : r.bundleVersions) {
            if (v != null && v.startsWith("2020.3.") && !v.equals(CompatCatalog.ENGINE_VERSION)) {
                r.warnings.add("资源包出包版本 " + v + "，与当前引擎 " + CompatCatalog.ENGINE_VERSION + " 不完全一致；同小版本通常可读。");
                break;
            }
        }
        if (r.apiRefs.size() >= 8) {
            r.warnings.add("这个 Mod 引用了 " + r.apiRefs.size() + " 个游戏接口，属于深度耦合，换版本时优先复查它。");
        }

        ModProfile prof = ModProfile.read(root, title, standard);
        r.modType = prof.type;
        r.description = prof.description == null ? "" : prof.description;
        r.author = prof.author == null ? "" : prof.author;
        r.version = prof.version == null ? "" : prof.version;
        r.gameVersion = prof.gameVersion == null ? "" : prof.gameVersion;
        if (r.description.isEmpty()) r.suggestions.add("未识别到简介：可在 Mod 根目录或 ModAssets 放 介绍.txt/description.txt/README.md，管理器会自动展示。");
        if (!prof.missingDependencies.isEmpty()) r.warnings.add("缺少前置声明：" + prof.missingDependencies);

        String low = ((title == null ? "" : title) + " " + r.description).toLowerCase(Locale.US);
        boolean musI = low.contains("musi") || low.contains("m框架") || low.contains("m-frame") || hasName(dlls, "MOD_B98Qea");
        boolean fatury = hasName(dlls, "Fatury") || low.contains("fatury") || low.contains("f框架");
        if (musI) r.warnings.add("检测到 M/MUSI 立绘框架特征：与 Fatury/F框架类立绘改动同时启用时，可能出现立绘/资源冲突或崩溃。");
        if (fatury) r.warnings.add("检测到 Fatury/F框架特征：与 MUSI/M框架同时启用时，可能出现立绘/资源冲突或崩溃。");
        if (musI || fatury) r.suggestions.add("M框架与F框架建议只保留一个立绘方案；排查崩溃时先二选一测试。");

        boolean shenshi = low.contains("神识传音") || low.contains("xsmsx1") || hasName(dlls, "MOD_XSMSX1");
        int excelLike = countExt(r, ".json") + countExt(r, ".csv");
        if (shenshi || excelLike >= 20 || r.bundleCount >= 20) {
            r.warnings.add("该 Mod 体积/表格/资源包较多，长时间运行或与多个 Mod 叠加时，内存和表格补丁压力更大。");
            r.suggestions.add("若出现“用久了崩溃/进不去”，先单独启用此 Mod，并关闭其它大表格/大资源 Mod 排查。");
        }
        if (r.bundleCount >= 30) r.suggestions.add("资源包很多：建议减少同时启用的大资源 Mod，避免加载阶段内存峰值过高。");
        if (r.apiRefs.size() >= 8 || hasHarmonyAny(r)) r.suggestions.add("深度补丁 Mod 建议单独测试；更新游戏版本后优先复查。");
        if (!r.standard) r.suggestions.add("非标准包请重新导出带 ModExportData.cache 的版本，否则游戏不会加载。");

        r.risk = CompatCatalog.riskLevel(r.apiRefs.size(), hasHarmonyAny(r), hasDecryptFail(r));
        if ((musI || fatury || shenshi) && r.risk < 1) r.risk = 1;
        r.riskText = CompatCatalog.riskText(r.risk);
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

    private static boolean hasName(List<File> files, String needle) {
        if (needle == null) return false;
        String n = needle.toLowerCase(Locale.US);
        for (File f : files) {
            String name = f.getName().toLowerCase(Locale.US);
            if (name.contains(n)) return true;
        }
        return false;
    }

    private static int countExt(ModInspectReport r, String ext) {
        Integer n = r.counts.get(ext);
        return n == null ? 0 : n;
    }

    private static boolean hasHarmonyAny(ModInspectReport r) {
        for (ModInspectReport.DllFinding d : r.dlls) if (d.harmony) return true;
        return false;
    }

    private static boolean hasDecryptFail(ModInspectReport r) {
        for (ModInspectReport.AssertFinding a : r.asserts) if (!a.decrypted) return true;
        return false;
    }
}
