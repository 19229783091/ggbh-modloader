package com.ggbh.loader.analysis;

import java.io.File;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * Mod 的“自我介绍”：类型判定 + 作者/版本/适用版本/简介/依赖声明。
 *
 * 这些信息都是包里自带的文本文件（author.txt、version.txt、gameVersion.txt、
 * 介绍.txt 等），电脑端导出时会写进 Mod 目录；文件夹导入的包可能没有，读到多少算多少。
 */
public final class ModProfile {

    public static final int RANK_FRAMEWORK = 0;
    public static final int RANK_CODE_EXT = 1;
    public static final int RANK_DATA = 2;
    public static final int RANK_RESOURCE = 3;
    public static final int RANK_OTHER = 4;

    public String type = "其它";
    public int rank = RANK_OTHER;
    public String author;
    public String version;
    public String gameVersion;
    public String description;
    public boolean standard;
    public int files;
    public long bytes;
    public final List<String> dependencies = new ArrayList<>();
    public final List<String> missingDependencies = new ArrayList<>();

    public static ModProfile read(File root, String title, boolean standard) {
        ModProfile p = new ModProfile();
        p.standard = standard;
        if (root == null) return p;
        p.rank = rankOf(root, title);
        p.type = label(p.rank);
        p.author = firstLine(root, "author.txt", "作者.txt");
        p.version = firstLine(root, "version.txt", "版本.txt");
        p.gameVersion = firstLine(root, "gameVersion.txt", "适用版本.txt");
        p.description = resolveDescription(root, title);
        p.dependencies.addAll(lines(root, "dependencies.txt"));
        p.files = count(root, 0);
        p.bytes = size(root, 0);
        return p;
    }

    /** 自动识别简介：根目录常见文件 -> 常见子目录 -> distribution/asset 元数据 -> 深度扫描小文本。 */
    private static String resolveDescription(File root, String title) {
        String d = firstText(root, "介绍.txt", "description.txt", "README.md", "readme.txt", "说明.txt", "简介.txt", "about.txt");
        if (d != null) return cleanDesc(d);
        // 常见子目录（M框架/视频立绘框架等会把说明放子目录）
        String[] subDirs = {"ModAssets", "ModAssets/VideoPortraitFramework", "ModCode", "ModRes", "ModExcel"};
        String[] names = {"介绍.txt", "description.txt", "README.md", "readme.txt", "说明.txt", "简介.txt", "about.txt"};
        for (String sd : subDirs) {
            File dir = new File(root, sd);
            if (!dir.isDirectory()) continue;
            d = firstText(dir, names);
            if (d != null) return cleanDesc(d);
        }
        // distribution.json / asset.yml 提供结构化元信息，拼成可读简介
        String meta = metaDescription(root);
        if (meta != null) return cleanDesc(meta);
        // 最后兜底：深度扫描小文本文件（排除 Workbench/node_modules 等大目录）
        d = scanDescription(root, 0);
        return d == null ? null : cleanDesc(d);
    }

    private static String metaDescription(File root) {
        // M框架 distribution.json
        File dist = findFile(root, "distribution.json", 4);
        if (dist != null) {
            String t = text(dist, 128 * 1024);
            if (t != null) {
                String sv = jsonString(t, "frameworkVersion");
                String wv = jsonString(t, "workbenchVersion");
                String sid = jsonString(t, "soleId");
                StringBuilder sb = new StringBuilder();
                sb.append("MUSI/视频立绘框架分发包");
                if (sv != null) sb.append(" · 框架版本 ").append(sv);
                if (wv != null) sb.append(" · 工作台 ").append(wv);
                if (sid != null) sb.append(" · soleId ").append(sid);
                return sb.toString();
            }
        }
        // asset.yml (Fatury 等)
        File assetYml = new File(root, "ModAssets/asset.yml");
        if (!assetYml.isFile()) assetYml = findFile(root, "asset.yml", 3);
        if (assetYml != null) {
            String t = text(assetYml, 64 * 1024);
            if (t != null && !t.trim().isEmpty()) {
                String brief = t.trim().replaceAll("\\s+", " ");
                if (brief.length() > 120) brief = brief.substring(0, 120) + "…";
                return "包含资产配置：" + brief;
            }
        }
        return null;
    }

    private static String jsonString(String json, String key) {
        if (json == null) return null;
        String needle = "\"" + key + "\"";
        int i = json.indexOf(needle);
        if (i < 0) return null;
        i = json.indexOf(':', i + needle.length());
        if (i < 0) return null;
        i++;
        while (i < json.length() && Character.isWhitespace(json.charAt(i))) i++;
        if (i >= json.length() || json.charAt(i) != '"') return null;
        int j = json.indexOf('"', i + 1);
        if (j < 0) return null;
        String v = json.substring(i + 1, j).trim();
        return v.isEmpty() ? null : v;
    }

    private static File findFile(File dir, String name, int depth) {
        if (dir == null || depth < 0) return null;
        File[] kids = dir.listFiles();
        if (kids == null) return null;
        File best = null;
        for (File k : kids) {
            if (k.isFile() && name.equalsIgnoreCase(k.getName())) return k;
        }
        for (File k : kids) {
            if (!k.isDirectory()) continue;
            String n = k.getName();
            if (isIgnoredDir(n)) continue;
            File f = findFile(k, name, depth - 1);
            if (f != null) return f;
        }
        return best;
    }

    private static String scanDescription(File dir, int depth) {
        if (dir == null || depth > 4) return null;
        File[] kids = dir.listFiles();
        if (kids == null) return null;
        // 优先文件，再目录
        for (File k : kids) {
            if (!k.isFile()) continue;
            String n = k.getName().toLowerCase(Locale.ROOT);
            if (!(n.endsWith(".txt") || n.endsWith(".md"))) continue;
            if (!(n.contains("介绍") || n.contains("说明") || n.contains("简介") || n.contains("readme") || n.contains("description") || n.contains("about"))) continue;
            String t = text(k, 256 * 1024);
            if (t == null) continue;
            t = cleanDesc(t);
            if (t != null && t.length() >= 4) return t;
        }
        for (File k : kids) {
            if (!k.isDirectory()) continue;
            if (isIgnoredDir(k.getName())) continue;
            String t = scanDescription(k, depth + 1);
            if (t != null) return t;
        }
        return null;
    }

    private static boolean isIgnoredDir(String name) {
        if (name == null) return true;
        String n = name.toLowerCase(Locale.ROOT);
        return n.equals("node_modules") || n.equals("workbench") || n.equals(".git") || n.equals("build") || n.equals("dist") || n.equals("library") || n.equals("temp") || n.equals("logs");
    }

    private static String cleanDesc(String t) {
        if (t == null) return null;
        String s = t.replace('\uFEFF', ' ').trim();
        if (s.isEmpty()) return null;
        // 去掉明显是路径提示/占位说明的噪音行
        String[] lines = s.split("\\R");
        StringBuilder sb = new StringBuilder();
        for (String line : lines) {
            String l = line.trim();
            if (l.isEmpty()) { if (sb.length() > 0 && sb.charAt(sb.length() - 1) != '\n') sb.append('\n'); continue; }
            if (l.startsWith("在代码中获取模组根目录")) continue;
            if (l.equals("这个目录下的所有文件都会被一起导出（打开查看说明）.txt")) continue;
            if (sb.length() > 0 && sb.charAt(sb.length() - 1) != '\n') sb.append('\n');
            sb.append(l);
            if (sb.length() > 600) break;
        }
        String out = sb.toString().trim();
        if (out.isEmpty()) return null;
        return out.length() > 600 ? out.substring(0, 600) + "…" : out;
    }

    /** 排序分档：0 框架/前置，1 代码扩展，2 数据表，3 资源，4 其它。 */
    public static int rankOf(File root, String title) {
        if (root == null) return RANK_OTHER;
        String n = title == null ? "" : title.toLowerCase(Locale.US);
        boolean code = new File(root, "ModCode").isDirectory();
        boolean assets = new File(root, "ModAssets").isDirectory();
        boolean excel = new File(root, "ModExcel").isDirectory();
        boolean res = new File(root, "ModRes").isDirectory();
        boolean byName = n.contains("框架") || n.contains("前置") || n.contains("核心库")
                || n.contains("framework") || n.contains("lib") || n.contains("api");
        if (byName) return RANK_FRAMEWORK;
        if (code && !assets && !excel && !res) return RANK_FRAMEWORK;
        if (code) return RANK_CODE_EXT;
        if (excel && !assets && !res) return RANK_DATA;
        if (assets || res) return RANK_RESOURCE;
        return RANK_OTHER;
    }

    public static String label(int rank) {
        switch (rank) {
            case RANK_FRAMEWORK: return "框架/前置";
            case RANK_CODE_EXT:  return "代码扩展";
            case RANK_DATA:      return "数据表";
            case RANK_RESOURCE:  return "资源/立绘";
            default:             return "其它";
        }
    }

    /** 一句话摘要，列表里用。 */
    public String brief() {
        StringBuilder sb = new StringBuilder(type);
        if (version != null) sb.append(" · v").append(version);
        if (author != null) sb.append(" · ").append(author);
        return sb.toString();
    }

    // ------------------------------------------------------------------ io

    private static String firstLine(File root, String... names) {
        for (String n : names) {
            File f = new File(root, n);
            if (!f.isFile()) continue;
            String t = text(f, 4096);
            if (t == null) continue;
            String first = t.trim().split("\\R", 2)[0].trim();
            if (!first.isEmpty()) return first;
        }
        return null;
    }

    private static String firstText(File root, String... names) {
        for (String n : names) {
            File f = new File(root, n);
            if (!f.isFile()) continue;
            String t = text(f, 256 * 1024);
            if (t == null) continue;
            t = t.trim();
            if (!t.isEmpty()) return t.length() > 600 ? t.substring(0, 600) + "…" : t;
        }
        return null;
    }

    private static List<String> lines(File root, String name) {
        List<String> out = new ArrayList<>();
        File f = new File(root, name);
        if (!f.isFile()) return out;
        String t = text(f, 256 * 1024);
        if (t == null) return out;
        for (String line : t.split("\\R")) {
            String s = line.trim();
            if (s.isEmpty() || s.startsWith("#")) continue;
            out.add(s);
        }
        return out;
    }

    private static String text(File f, long maxBytes) {
        try {
            long len = f.length();
            if (len <= 0 || len > maxBytes) return null;
            return new String(Files.readAllBytes(f.toPath()), StandardCharsets.UTF_8);
        } catch (Throwable t) {
            return null;
        }
    }

    private static int count(File d, int depth) {
        if (d == null || depth > 12) return 0;
        File[] kids = d.listFiles();
        if (kids == null) return 0;
        int n = 0;
        for (File k : kids) {
            if (k.isDirectory()) n += count(k, depth + 1);
            else n++;
        }
        return n;
    }

    private static long size(File d, int depth) {
        if (d == null || depth > 12) return 0;
        File[] kids = d.listFiles();
        if (kids == null) return 0;
        long n = 0;
        for (File k : kids) {
            if (k.isDirectory()) n += size(k, depth + 1);
            else n += k.length();
        }
        return n;
    }
}
