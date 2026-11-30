package com.ggbh.loader.analysis;

import java.io.File;
import java.io.FileInputStream;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.List;

/**
 * 纯 Java 的 .NET 程序集体检：PE 头 → CLI 头 → 元数据根 → #Strings 堆。
 *
 * 不依赖 dnlib / pythonnet：Android 上没有 CLR，所以只做静态读取。
 * 读到的信息足够回答三个问题：
 *   1. 这是不是一个可被 Mono 加载的托管 DLL（CLR 版本、是否 IL only）；
 *   2. 它有没有引用 Harmony（有没有在打补丁）；
 *   3. 它直接引用了哪些游戏类型（换版本时最可能漂移的地方）。
 */
public final class PeMetadataProbe {
    public static final class Result {
        public String error;
        public String machine;
        public String clr;
        public int stringCount;
        public boolean usesHarmony;
        public boolean ilOnly;
        public final List<String> gameApiHits = new ArrayList<>();
        public final List<String> errors = new ArrayList<>();
        public long bytes;

        public boolean ok() { return error == null; }
    }

    private PeMetadataProbe() {}

    public static Result probe(File f) {
        Result r = new Result();
        try {
            r.bytes = f.length();
            // 只读前缀 + 元数据段：最大 64MB，避免误读超大文件
            byte[] b = readHead(f, 64L * 1024 * 1024);
            if (b.length < 0x40) { r.error = "文件过小"; return r; }
            if (b[0] != 'M' || b[1] != 'Z') { r.error = "不是 PE 文件"; return r; }
            int pe = u32(b, 0x3C);
            if (pe <= 0 || pe + 24 > b.length) { r.error = "PE 头越界"; return r; }
            if (!(b[pe] == 'P' && b[pe + 1] == 'E' && b[pe + 2] == 0)) { r.error = "PE 签名错误"; return r; }

            int machine = u16(b, pe + 4);
            r.machine = String.format("0x%04x", machine);
            int nsec = u16(b, pe + 6);
            int optSize = u16(b, pe + 20);
            int opt = pe + 24;
            int magic = u16(b, opt);
            int ddOff = opt + (magic == 0x10B ? 96 : 112);
            int[] secVA = new int[nsec], secVS = new int[nsec], secRaw = new int[nsec], secRAWSZ = new int[nsec];
            int secOff = opt + optSize;
            for (int i = 0; i < nsec; i++) {
                int o = secOff + i * 40;
                if (o + 24 > b.length) { r.error = "节表越界"; return r; }
                secVS[i] = u32(b, o + 8);
                secVA[i] = u32(b, o + 12);
                secRAWSZ[i] = u32(b, o + 16);
                secRaw[i] = u32(b, o + 20);
            }
            int cliRva = u32(b, ddOff + 14 * 8);
            if (cliRva == 0) { r.error = "没有 CLI 头（非托管程序集）"; return r; }
            int cliOff = rva2off(cliRva, secVA, secVS, secRaw, secRAWSZ, b.length);
            if (cliOff < 0) { r.error = "CLI 头 RVA 无法映射"; return r; }
            int mdRva = u32(b, cliOff + 8);
            int mdOff = rva2off(mdRva, secVA, secVS, secRaw, secRAWSZ, b.length);
            if (mdOff < 0) { r.error = "元数据 RVA 无法映射"; return r; }

            if (!(b[mdOff] == 'B' && b[mdOff + 1] == 'S' && b[mdOff + 2] == 'J' && b[mdOff + 3] == 'B')) {
                r.error = "元数据魔数不是 BSJB";
                return r;
            }
            int verLen = u32(b, mdOff + 12);
            int versionOff = mdOff + 16;
            r.clr = readString(b, versionOff, Math.min(verLen, 64)).replace("\0", "");
            int after = versionOff + verLen + 2; // flags u16
            int streamCount = u16(b, after);
            int o = after + 2;
            int stringsOff = -1, stringsSize = 0;
            for (int i = 0; i < streamCount; i++) {
                if (o + 8 > b.length) break;
                int off = u32(b, o);
                int size = u32(b, o + 4);
                o += 8;
                int nameStart = o;
                int nameEnd = nameStart;
                while (nameEnd < b.length && b[nameEnd] != 0) nameEnd++;
                String name = readString(b, nameStart, nameEnd - nameStart);
                o = (nameEnd + 4) & ~3; // 流名后按 4 字节对齐
                if ("#Strings".equals(name)) { stringsOff = mdOff + off; stringsSize = size; }
            }
            if (stringsOff < 0) { r.error = "#Strings 堆缺失"; return r; }
            stringsSize = (int) Math.min(stringsSize, b.length - stringsOff);
            List<String> names = splitStrings(b, stringsOff, stringsSize);
            r.stringCount = names.size();
            for (String n : names) {
                if (n.contains("Harmony") || n.equals("HarmonyPatch")) r.usesHarmony = true;
                for (String api : CompatCatalog.GAME_API) {
                    if (api.equals(n) && !r.gameApiHits.contains(api)) r.gameApiHits.add(api);
                }
            }
            // 判断 IL only：CLI 头 Flags bit0 (COMIMAGE_FLAGS_ILONLY)
            r.ilOnly = (u32(b, cliOff + 16) & 1) != 0;
        } catch (Throwable t) {
            r.error = "读取失败：" + t.getClass().getSimpleName();
            r.errors.add(String.valueOf(t.getMessage()));
        }
        return r;
    }

    private static List<String> splitStrings(byte[] b, int off, int len) {
        List<String> out = new ArrayList<>();
        int start = off, end = off + len;
        int cur = start;
        for (int i = start; i < end; i++) {
            if (b[i] == 0) {
                if (i > cur) out.add(readString(b, cur, i - cur));
                cur = i + 1;
            }
        }
        return out;
    }

    private static int rva2off(int rva, int[] va, int[] vs, int[] raw, int[] rawsz, int fileLen) {
        for (int i = 0; i < va.length; i++) {
            int size = Math.max(vs[i], rawsz[i]);
            if (rva >= va[i] && rva < va[i] + size) {
                int off = raw[i] + (rva - va[i]);
                return off >= 0 && off < fileLen ? off : -1;
            }
        }
        return -1;
    }

    private static byte[] readHead(File f, long max) throws Exception {
        long n = Math.min(f.length(), max);
        byte[] b = new byte[(int) n];
        try (InputStream in = new FileInputStream(f)) {
            int r = 0;
            while (r < b.length) {
                int m = in.read(b, r, b.length - r);
                if (m < 0) break;
                r += m;
            }
            if (r < b.length) {
                byte[] cut = new byte[r];
                System.arraycopy(b, 0, cut, 0, r);
                return cut;
            }
        }
        return b;
    }

    private static int u16(byte[] b, int o) {
        return (b[o] & 0xFF) | ((b[o + 1] & 0xFF) << 8);
    }

    private static int u32(byte[] b, int o) {
        return (b[o] & 0xFF) | ((b[o + 1] & 0xFF) << 8) | ((b[o + 2] & 0xFF) << 16) | ((b[o + 3] & 0xFF) << 24);
    }

    private static String readString(byte[] b, int off, int len) {
        return new String(b, off, Math.max(0, Math.min(len, b.length - off)), java.nio.charset.Charset.forName("ISO-8859-1"));
    }
}
