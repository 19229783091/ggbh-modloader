package com.ggbh.loader.analysis;

import java.io.File;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

/**
 * 加载顺序引擎（纯逻辑，不做 IO 副作用）。
 *
 * 三层规则，优先级从高到低：
 *   1. 用户钉住：pinned=true 的条目固定在自己当前的 order 位置上，自动排序不再挪动它；
 *   2. 显式依赖：Mod 根目录里若有 {@code mod.order.json}
 *      （{"prerequisite": ["<id 或标题>"], "priority": 10}），按依赖做拓扑排序，成环直接报错；
 *   3. 启发式：没有声明时按内容类型排——框架（只带 C# 代码）→ 核心补丁（assert*.bin）
 *      → 数据表（ModExcel）→ 资源（ModRes）→ 其它。同一资源被多个 Mod 覆盖时，
 *      越靠后覆盖越新，所以“更具体/更靠内容侧”的排后面。
 *
 * 顺序最终写回 entry.json 的 order 字段；game 侧顺序用 ModDiagnostics 的
 * GetLoadOrderData().mods 核对（见 runtime/Bridge/ModDiagnostics.cs）。
 */
public final class ModOrderEngine {
    public static final class Plan {
        public final List<EntryRef> ordered = new ArrayList<>();
        public final List<String> notes = new ArrayList<>();
        public final List<String> errors = new ArrayList<>();
    }

    /** 引擎只需要这几个字段，避免和 UI 层耦合。 */
    public static final class EntryRef {
        public String id;
        public String title;
        public boolean pinned;
        public int order;
        public File payload;
        public Object tag;
    }

    private ModOrderEngine() {}

    public static Plan plan(List<EntryRef> entries) {
        Plan p = new Plan();
        Map<String, EntryRef> byId = new LinkedHashMap<>();
        Map<String, EntryRef> byTitle = new HashMap<>();
        for (EntryRef e : entries) {
            byId.put(e.id, e);
            if (e.title != null) byTitle.put(e.title.toLowerCase(Locale.US), e);
        }

        // 依赖图：edges[a] 里放 a 必须先于的节点（prerequisite）
        Map<String, List<String>> prereq = new LinkedHashMap<>();
        Map<String, Integer> priority = new HashMap<>();
        for (EntryRef e : entries) {
            prereq.put(e.id, new ArrayList<>());
            priority.put(e.id, 0);
            readOrderFile(e, byId, byTitle, prereq, priority, p);
        }

        List<EntryRef> remaining = new ArrayList<>(entries);
        // 稳定起点：先按 优先级(高→低)、类型分、标题 排，保证结果可复现
        remaining.sort((a, b) -> {
            int c = Integer.compare(priority.getOrDefault(b, 0), priority.getOrDefault(a, 0));
            if (c != 0) return c;
            c = Integer.compare(category(a), category(b));
            if (c != 0) return c;
            return String.valueOf(a.title).compareToIgnoreCase(String.valueOf(b.title));
        });

        // Kahn 拓扑：每次取“所有前置都已排好”的第一个候选
        List<EntryRef> sorted = new ArrayList<>();
        java.util.Set<String> placed = new java.util.HashSet<>();
        int guard = 0;
        while (!remaining.isEmpty() && guard++ < entries.size() * entries.size() + 8) {
            EntryRef pick = null;
            for (EntryRef cand : remaining) {
                boolean ready = true;
                for (String pid : prereq.getOrDefault(cand.id, java.util.Collections.emptyList())) {
                    if (!placed.contains(pid)) { ready = false; break; }
                }
                if (ready) { pick = cand; break; }
            }
            if (pick == null) {
                p.errors.add("检测到循环依赖："
                        + joinIds(remaining) + "；已退回按类型排序。");
                sorted.addAll(remaining);
                break;
            }
            sorted.add(pick);
            placed.add(pick.id);
            remaining.remove(pick);
        }

        // 应用钉住：钉住的条目占住它原来的槽位，其余条目按计算结果顺次填空
        int n = sorted.size();
        Map<Integer, EntryRef> pinnedAt = new LinkedHashMap<>();
        for (EntryRef e : entries) {
            if (e.pinned && e.order >= 0 && e.order < n) pinnedAt.put(e.order, e);
        }
        List<EntryRef> queue = new ArrayList<>();
        for (EntryRef e : sorted) {
            if (!pinnedAt.containsValue(e)) queue.add(e);
        }
        List<EntryRef> result = new ArrayList<>(n);
        int qi = 0;
        for (int slot = 0; slot < n; slot++) {
            EntryRef pin = pinnedAt.get(slot);
            if (pin != null) result.add(pin);
            else if (qi < queue.size()) result.add(queue.get(qi++));
        }
        // 兜底：钉位异常（多个条目抢同一槽位）时，别把条目弄丢
        for (EntryRef e : sorted) {
            if (!result.contains(e)) result.add(e);
        }
        p.ordered.clear();
        p.ordered.addAll(result);
        if (!p.errors.isEmpty()) p.notes.add("排序有冲突，已按类型兜底，请检查依赖声明。");
        return p;
    }

    private static void readOrderFile(EntryRef e, Map<String, EntryRef> byId, Map<String, EntryRef> byTitle,
                                      Map<String, List<String>> prereq, Map<String, Integer> priority, Plan p) {
        if (e.payload == null) return;
        File f = new File(e.payload, "mod.order.json");
        if (!f.isFile()) return;
        try {
            String text = new String(java.nio.file.Files.readAllBytes(f.toPath()),
                    java.nio.charset.StandardCharsets.UTF_8);
            org.json.JSONObject j = new org.json.JSONObject(text);
            priority.put(e.id, j.optInt("priority", 0));
            org.json.JSONArray arr = j.optJSONArray("prerequisite");
            if (arr != null) {
                for (int i = 0; i < arr.length(); i++) {
                    String ref = arr.optString(i, "").trim();
                    if (ref.isEmpty()) continue;
                    EntryRef target = byId.get(ref);
                    if (target == null) target = byTitle.get(ref.toLowerCase(Locale.US));
                    if (target == null) {
                        p.notes.add(e.title + " 声明的前置 “" + ref + "” 不在仓库里，已忽略。");
                        continue;
                    }
                    prereq.get(e.id).add(target.id);
                }
            }
        } catch (Throwable t) {
            p.notes.add(e.title + " 的 mod.order.json 解析失败：" + t.getClass().getSimpleName());
        }
    }

    /** 0 框架 / 1 核心补丁 / 2 数据表 / 3 资源 / 4 其它；框架最先加载。 */
    static int category(EntryRef e) {
        if (e.payload == null) return 4;
        boolean code = new File(e.payload, "ModCode").isDirectory();
        boolean assets = new File(e.payload, "ModAssets").isDirectory();
        boolean excel = new File(e.payload, "ModExcel").isDirectory();
        boolean res = new File(e.payload, "ModRes").isDirectory();
        if (code && !assets && !excel && !res) return 0;
        if (assets) return 1;
        if (excel) return 2;
        if (res) return 3;
        return 4;
    }

    private static String joinIds(List<EntryRef> list) {
        StringBuilder sb = new StringBuilder();
        for (EntryRef e : list) {
            if (sb.length() > 0) sb.append("、");
            sb.append(e.title != null ? e.title : e.id);
        }
        return sb.toString();
    }
}
