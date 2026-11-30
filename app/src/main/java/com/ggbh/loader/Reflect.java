package com.ggbh.loader;

import java.lang.reflect.Field;
import java.lang.reflect.Method;

/** 反射小工具：只保留本项目用到的几种形态。 */
final class Reflect {
    static Field field(Class<?> c, String name) throws NoSuchFieldException {
        Class<?> k = c;
        while (k != null) {
            try {
                Field f = k.getDeclaredField(name);
                f.setAccessible(true);
                return f;
            } catch (NoSuchFieldException ignored) {
                k = k.getSuperclass();
            }
        }
        throw new NoSuchFieldException(name + " in " + c.getName());
    }

    static Object get(Field f, Object target) throws IllegalAccessException {
        return f.get(target);
    }

    static void set(Field f, Object target, Object value) throws IllegalAccessException {
        f.set(target, value);
    }

    static Method method(Class<?> c, String name, Class<?>... sig) throws NoSuchMethodException {
        Method m = c.getMethod(name, sig);
        m.setAccessible(true);
        return m;
    }
}
