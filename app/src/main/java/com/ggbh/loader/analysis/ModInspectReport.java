package com.ggbh.loader.analysis;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

/**
 * 体检结果：只读的静态分析产物。UI 直接读这个对象渲染，落盘时转 JSON。
 */
public final class ModInspectReport {
    public static final class DllFinding {
        public String path;
        public String machine;
        public String clr;
        public int strings;
        public boolean harmony;
        public String error;
        public final List<String> apiHits = new ArrayList<>();
    }

    public static final class AssertFinding {
        public String path;
        public boolean decrypted;
        public String profile;
        public String magic;
        public String error;
    }

    public String id = "";
    public String title = "";
    public boolean standard;
    public long bytes;
    public int fileCount;
    public String generatedAt = "";

    public final Map<String, Integer> counts = new LinkedHashMap<>();
    public int bundleCount;
    public final Set<String> bundleVersions = new LinkedHashSet<>();
    public final List<DllFinding> dlls = new ArrayList<>();
    public final List<AssertFinding> asserts = new ArrayList<>();
    public final Set<String> apiRefs = new LinkedHashSet<>();
    public final List<String> warnings = new ArrayList<>();
    public int risk;
    public String riskText = "低";
    /** 引擎版本与包版本是否同小版本，来自 CompatCatalog。 */
    public String engineVersion = CompatCatalog.ENGINE_VERSION;

    public String toText() {
        StringBuilder sb = new StringBuilder();
        sb.append(title).append("\n");
        sb.append("ID ").append(id.length() > 12 ? id.substring(0, 12) + "…" : id).append("　");
        sb.append(standard ? "标准包" : "非标准包（缺 ModExportData.cache）").append("\n");
        sb.append("体积 ").append(pretty(bytes)).append("　文件 ").append(fileCount).append(" 个\n");
        sb.append("兼容风险 ").append(riskText).append("　引擎 ").append(engineVersion).append("\n\n");

        if (!counts.isEmpty()) {
            sb.append("【内容构成】\n");
            for (Map.Entry<String, Integer> e : counts.entrySet()) {
                if (e.getValue() > 0) sb.append("  ").append(e.getKey()).append(" × ").append(e.getValue()).append("\n");
            }
            sb.append("\n");
        }

        sb.append("【资源包】").append(bundleCount).append(" 个");
        if (!bundleVersions.isEmpty()) sb.append("，出包版本 ").append(join(bundleVersions));
        sb.append("\n\n");

        if (!dlls.isEmpty()) {
            sb.append("【程序集】").append(dlls.size()).append(" 个\n");
            for (DllFinding d : dlls) {
                sb.append("  ").append(d.path).append("\n");
                if (d.error != null) {
                    sb.append("    读不了：").append(d.error).append("\n");
                    continue;
                }
                sb.append("    ").append(d.clr).append(" / ").append(d.machine);
                sb.append(d.harmony ? " / 引用 Harmony" : "");
                sb.append(" / 字符串 ").append(d.strings).append("\n");
                if (!d.apiHits.isEmpty()) sb.append("    引用游戏接口：").append(join(d.apiHits)).append("\n");
            }
            sb.append("\n");
        }

        if (!asserts.isEmpty()) {
            sb.append("【加密资源】").append(asserts.size()).append(" 个\n");
            for (AssertFinding a : asserts) {
                sb.append("  ").append(a.path).append(" → ");
                if (a.decrypted) sb.append("可解密（").append(a.profile).append("，" ).append(a.magic).append("）\n");
                else sb.append("未能识别密文头（key 可能已随版本变化）\n");
            }
            sb.append("\n");
        }

        sb.append("【结论】\n");
        if (!warnings.isEmpty()) {
            for (String w : warnings) sb.append("  · ").append(w).append("\n");
        } else {
            sb.append("  · 没发现明显风险。\n");
        }
        sb.append("  · 这是静态体检：引用到的接口仍在，不代表运行时一定可用；");
        sb.append("真正的冒烟要起游戏加载这个 Mod 才能确认。\n");
        return sb.toString();
    }

    public String toJson() {
        try {
            org.json.JSONObject j = new org.json.JSONObject();
            j.put("id", id);
            j.put("title", title);
            j.put("standard", standard);
            j.put("bytes", bytes);
            j.put("fileCount", fileCount);
            j.put("generatedAt", generatedAt);
            j.put("bundleCount", bundleCount);
            j.put("bundleVersions", new org.json.JSONArray(bundleVersions));
            j.put("apiRefs", new org.json.JSONArray(apiRefs));
            j.put("risk", risk);
            j.put("riskText", riskText);
            j.put("engineVersion", engineVersion);
            org.json.JSONObject c = new org.json.JSONObject();
            for (Map.Entry<String, Integer> e : counts.entrySet()) c.put(e.getKey(), e.getValue());
            j.put("counts", c);
            org.json.JSONArray da = new org.json.JSONArray();
            for (DllFinding d : dlls) {
                org.json.JSONObject o = new org.json.JSONObject();
                o.put("path", d.path);
                o.put("machine", String.valueOf(d.machine));
                o.put("clr", String.valueOf(d.clr));
                o.put("strings", d.strings);
                o.put("harmony", d.harmony);
                o.put("error", String.valueOf(d.error));
                o.put("apiHits", new org.json.JSONArray(d.apiHits));
                da.put(o);
            }
            j.put("dlls", da);
            org.json.JSONArray aa = new org.json.JSONArray();
            for (AssertFinding a : asserts) {
                org.json.JSONObject o = new org.json.JSONObject();
                o.put("path", a.path);
                o.put("decrypted", a.decrypted);
                o.put("profile", String.valueOf(a.profile));
                o.put("magic", String.valueOf(a.magic));
                aa.put(o);
            }
            j.put("asserts", aa);
            j.put("warnings", new org.json.JSONArray(warnings));
            return j.toString(1);
        } catch (Throwable t) {
            return "{\"error\":\"" + t.getClass().getSimpleName() + "\"}";
        }
    }

    private static String join(Iterable<String> it) {
        StringBuilder sb = new StringBuilder();
        for (String s : it) {
            if (sb.length() > 0) sb.append("、");
            sb.append(s);
        }
        return sb.toString();
    }

    public static String pretty(long n) {
        if (n < 1024) return n + " B";
        if (n < 1024 * 1024) return String.format("%.1f KB", n / 1024.0);
        if (n < 1024L * 1024 * 1024) return String.format("%.1f MB", n / 1024.0 / 1024.0);
        return String.format("%.2f GB", n / 1024.0 / 1024.0 / 1024.0);
    }
}
