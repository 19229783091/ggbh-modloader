package com.ggbh.loader.analysis;

import java.io.File;
import java.io.FileInputStream;
import java.io.InputStream;

import javax.crypto.Cipher;
import javax.crypto.spec.IvParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/**
 * assert*.bin 体检：用登记表里的 AES 配置试解前 4 KB，看明文头是什么。
 *
 * 真机验证过的两件事：
 *   - assert2.bin（AES-128 / 固定 IV）解出来是 MZ 开头，即一个 .NET DLL；
 *   - assert1.bin 的 AES-256 配置在本版游戏上解不开（首块明显不是明文），
 *     说明 key 可能随版本变过。所以这里必须允许“解不开”，只作为提示。
 */
public final class CryptoProbe {
    public static final class Result {
        public boolean attempted;
        public boolean decrypted;
        public String profile;
        public String magic;
        public String error;
        public long bytes;
    }

    private CryptoProbe() {}

    public static Result probe(File f) {
        Result r = new Result();
        r.bytes = f.length();
        r.attempted = true;
        byte[] head = new byte[4096];
        int n = 0;
        try (InputStream in = new FileInputStream(f)) {
            int m;
            while (n < head.length && (m = in.read(head, n, head.length - n)) > 0) n += m;
        } catch (Throwable t) {
            r.error = "读取失败：" + t.getClass().getSimpleName();
            return r;
        }
        n = (n / 16) * 16;
        if (n < 16) { r.error = "文件不足一个 AES 块"; return r; }
        byte[] ct = new byte[n];
        System.arraycopy(head, 0, ct, 0, n);

        // 依次尝试登记表里的配置；能读出已知魔数即认为命中。
        tryProfile(r, ct, "assert2/AES-128", CompatCatalog.ASSERT2_KEY, CompatCatalog.ASSERT2_IV);
        if (!r.decrypted) tryProfile(r, ct, "assert1/AES-256", CompatCatalog.ASSERT1_KEY, CompatCatalog.ASSERT1_IV);
        if (!r.decrypted) tryProfile(r, ct, "assert1-as128", CompatCatalog.ASSERT2_KEY, CompatCatalog.ASSERT1_IV);
        return r;
    }

    private static void tryProfile(Result r, byte[] ct, String name, String keyHex, String ivHex) {
        try {
            byte[] kb = hex(keyHex), ib = hex(ivHex);
            Cipher c = Cipher.getInstance("AES/CBC/NoPadding");
            c.init(Cipher.DECRYPT_MODE, new SecretKeySpec(kb, "AES"), new IvParameterSpec(ib));
            byte[] pt = c.doFinal(ct);
            String magic = magicOf(pt);
            if (magic != null) {
                r.decrypted = true;
                r.profile = name;
                r.magic = magic;
            }
        } catch (Throwable ignore) {
            // 试解失败是正常路径：不同 mod 可能用不同 key
        }
    }

    private static String magicOf(byte[] pt) {
        if (pt.length >= 2 && pt[0] == 'M' && pt[1] == 'Z') return "PE/.NET DLL";
        if (pt.length >= 7 && pt[0] == 'U' && pt[1] == 'n' && pt[2] == 'i' && pt[3] == 't' && pt[4] == 'y') return "UnityFS";
        if (pt.length >= 4 && pt[0] == 'P' && pt[1] == 'K' && pt[2] == 3 && pt[3] == 4) return "ZIP";
        if (pt.length >= 8 && pt[0] == 0x89 && pt[1] == 'P' && pt[2] == 'N' && pt[3] == 'G') return "PNG";
        String s = new String(pt, 0, Math.min(pt.length, 64), java.nio.charset.Charset.forName("UTF-8"));
        if (s.trim().startsWith("{") || s.trim().startsWith("[")) return "JSON";
        return null;
    }

    private static byte[] hex(String s) {
        byte[] out = new byte[s.length() / 2];
        for (int i = 0; i < out.length; i++) {
            out[i] = (byte) Integer.parseInt(s.substring(i * 2, i * 2 + 2), 16);
        }
        return out;
    }
}
