package com.guigugame.modhost;

import java.net.URI;
import java.net.URISyntaxException;
import java.util.Locale;

public final class LoginUrlPolicy {
    private LoginUrlPolicy() {}

    private static URI parse(String s) {
        if (s == null || s.length() > 16384) return null;
        try {
            URI u = new URI(s);
            if (u.getRawUserInfo() != null || u.getHost() == null) return null;
            return u;
        } catch (URISyntaxException e) {
            return null;
        }
    }

    public static boolean isCallback(String s) {
        URI u = parse(s);
        if (u == null) return false;
        if (!"tapoauth".equalsIgnoreCase(u.getScheme())) return false;
        if (!"authorize".equalsIgnoreCase(u.getHost())) return false;
        if (u.getPort() != -1) return false;
        String path = u.getRawPath();
        if (path != null && !path.isEmpty()) return false;
        return u.getRawFragment() == null;
    }

    public static boolean isLoginPage(String s) {
        URI u = parse(s);
        if (u == null || !"https".equalsIgnoreCase(u.getScheme())) return false;
        int port = u.getPort();
        if (port != -1 && port != 443) return false;
        String host = u.getHost().toLowerCase(Locale.ROOT);
        String[] domains = {
                "taptap.cn", "taptap.com", "tapapis.cn", "tapapis.com",
                "taptap.io", "tap.io", "xdrnd.cn", "xdrnd.com", "taptapauth.com"
        };
        for (String d : domains) {
            if (host.equals(d) || host.endsWith("." + d)) return true;
        }
        return false;
    }

    public static boolean canNavigate(String s) {
        return isCallback(s) || isLoginPage(s);
    }
}
