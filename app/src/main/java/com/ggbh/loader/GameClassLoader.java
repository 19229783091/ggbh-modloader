package com.ggbh.loader;

import dalvik.system.DexClassLoader;

/**
 * 分流策略：
 *   java./javax./android./dalvik./sun./org.xml./org.w3c.  -> 父（系统）
 *   com.ggbh.loader.                                     -> 父（自己的桥，保证只有一份）
 *   其它                                                 -> 先从原游戏 APK 里找
 */
public final class GameClassLoader extends DexClassLoader {

    private static final String[] PARENT_PREFIX = {
            "java.", "javax.", "android.", "dalvik.", "sun.", "org.xml.", "org.w3c.", "com.ggbh.loader."
    };

    public GameClassLoader(String dexPath, String optimizedDir, String libPath, ClassLoader parent) {
        super(dexPath, optimizedDir, libPath, parent);
    }

    @Override
    protected Class<?> loadClass(String name, boolean resolve) throws ClassNotFoundException {
        if (isParentOwned(name)) return super.loadClass(name, resolve);

        Class<?> c = findLoadedClass(name);
        if (c == null) {
            try {
                c = findClass(name);
            } catch (ClassNotFoundException notInGame) {
                c = super.loadClass(name, false);
            }
        }
        if (resolve) resolveClass(c);
        return c;
    }

    private static boolean isParentOwned(String name) {
        for (String p : PARENT_PREFIX) if (name.startsWith(p)) return true;
        return false;
    }
}
