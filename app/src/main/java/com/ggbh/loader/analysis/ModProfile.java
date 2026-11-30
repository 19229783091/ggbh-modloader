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
        p.description = firstText(root, "介绍.txt", "description.txt", "README.md", "readme.txt", "说明.txt");
        p.dependencies.addAll(lines(root, "dependencies.txt"));
        p.files = count(root, 0);
        p.bytes = size(root, 0);
        return p;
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
            String t = text(f);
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
            String t = text(f);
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
        String t = text(f);
        if (t == null) return out;
        for (String line : t.split("\\R")) {
            String s = line.trim();
            if (s.isEmpty() || s.startsWith("#")) continue;
            out.add(s);
        }
        return out;
    }

    private static String text(File f) {
        try {
            long len = f.length();
            if (len <= 0 || len > 256 * 1024) return null;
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
