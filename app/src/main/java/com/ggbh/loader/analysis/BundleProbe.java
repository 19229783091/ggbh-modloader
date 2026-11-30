package com.ggbh.loader.analysis;

import java.io.File;
import java.io.FileInputStream;
import java.io.InputStream;
import java.util.LinkedHashSet;
import java.util.Set;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * 资源包体检：只看文件头，不解压、不解析类型树。
 *
 * 为什么不做完整解析：鬼谷八荒的 mod 资源包有多个出包工具版本，
 * 头部字段布局（版本串、块信息偏移）并不完全统一，写死解析器很容易误报。
 * 体检只需要回答两件事：是不是 UnityFS 包、出包时的 Unity 版本是多少。
 */
public final class BundleProbe {
    public static final class Result {
        public boolean isBundle;
        public String error;
        public long bytes;
        public final Set<String> versions = new LinkedHashSet<>();

        public String versionText() {
            if (versions.isEmpty()) return "未知";
            StringBuilder sb = new StringBuilder();
            for (String v : versions) {
                if (sb.length() > 0) sb.append(" / ");
                sb.append(v);
            }
            return sb.toString();
        }
    }

    /** 匹配 “2020.3.9f1” 之类的 Unity 版本串。 */
    private static final Pattern VERSION = Pattern.compile("(?:20|19|18)\\d{2}\\.\\d+\\.\\d+f\\d+");

    private BundleProbe() {}

    public static Result probe(File f) {
        Result r = new Result();
        r.bytes = f.length();
        byte[] head = new byte[4096];
        int n = 0;
        try (InputStream in = new FileInputStream(f)) {
            int m;
            while (n < head.length && (m = in.read(head, n, head.length - n)) > 0) n += m;
        } catch (Throwable t) {
            r.error = "读取失败：" + t.getClass().getSimpleName();
            return r;
        }
        String s = new String(head, 0, n, java.nio.charset.Charset.forName("ISO-8859-1"));
        for (String sig : CompatCatalog.BUNDLE_SIGNATURES) {
            if (s.contains(sig)) { r.isBundle = true; break; }
        }
        Matcher m = VERSION.matcher(s);
        while (m.find()) r.versions.add(m.group());
        return r;
    }
}
