using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using HarmonyLib;

namespace Bridge;

/// <summary>
/// Mod 侧日志与路径诊断。
///
/// 两个问题都要在这里解决：
///
/// 1. 原版 MelonLoader.dll 的 MelonLogger 只走 __android_log_write。实测该
///    DllImport 在本机静默失败，异常被吞后落到 Console.WriteLine，而我们的
///    Entry 没有像原版那样 Console.SetOut(AndroidLogWriter)，于是 Mod 自己的
///    诊断日志（Fatury 的 "RootPath：" / "Prefetch xxx" 等）全部消失。
///    这里把 MelonLogger 的公开入口接回 Status.Log。
///
/// 2. 代码 Mod 普遍用 g.mod.GetModPathRoot("&lt;6位ID&gt;") 解析自己的根目录
///    （Fatury 写死 q9CYCo），必须把游戏真实的解析结果打出来，否则无从判断
///    Mod 到底在往哪个目录找资源。
/// </summary>
internal static class ModDiagnostics
{
    internal static void Install()
    {
        RedirectConsole();
        InstallMelonLogBridge();
        DumpModPaths();
    }

    /// <summary>
    /// 兼容层用 Console.WriteLine 输出诊断（GameApi.Log）。Android 上 stdout 不进
    /// runtime.log，导致看不到自身日志。这里统一转到 Status.Log。
    /// </summary>
    private static void RedirectConsole()
    {
        Console.SetOut(new StatusWriter("[compat] "));
        Console.SetError(new StatusWriter("[compat:err] "));
    }

    private sealed class StatusWriter : TextWriter
    {
        private readonly string _prefix;
        internal StatusWriter(string prefix) => _prefix = prefix;
        public override Encoding Encoding => Encoding.UTF8;
        public override void WriteLine(string? value) => Status.Log(_prefix + value);
        public override void Write(string? value)
        {
            if (!string.IsNullOrEmpty(value)) Status.Log(_prefix + value);
        }
    }

    private static void InstallMelonLogBridge()
    {
        try
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies()
                               .FirstOrDefault(a => a.GetName().Name == "MelonLoader")
                           ?? Assembly.Load("MelonLoader");
            var loggerType = assembly.GetType("MelonLoader.MelonLogger", throwOnError: true);
            var harmony = new Harmony("com.ggbh.melonlog");
            var stringPatch = new HarmonyMethod(typeof(ModDiagnostics)
                .GetMethod(nameof(LogString), BindingFlags.Static | BindingFlags.NonPublic));
            var objectPatch = new HarmonyMethod(typeof(ModDiagnostics)
                .GetMethod(nameof(LogObject), BindingFlags.Static | BindingFlags.NonPublic));

            var patched = 0;
            foreach (var method in loggerType.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (method.Name != "Msg" && method.Name != "Warning" && method.Name != "Error") continue;
                var parameters = method.GetParameters();
                if (parameters.Length != 1) continue;
                if (parameters[0].ParameterType == typeof(string)) { harmony.Patch(method, stringPatch); patched++; }
                else if (parameters[0].ParameterType == typeof(object)) { harmony.Patch(method, objectPatch); patched++; }
            }
            Status.Log($"melon log bridge installed, methods={patched}");

            // 自检：patch 装完后主动走一次原入口。只有当这里出现 [melon] 前缀，
            // 才能证明后面 Fatury 一条日志都没有是真的没调用，而不是桥没接上。
            var selfTest = loggerType.GetMethod("Msg", new[] { typeof(string) });
            selfTest?.Invoke(null, new object[] { "ggbh log bridge self-test" });
        }
        catch (Exception e)
        {
            Status.Log("melon log bridge failed: " + e.Message);
        }
    }

    // Harmony 按参数名 __0 绑定原方法的第 0 个参数。
    private static bool LogString(string __0) { Status.Log("[melon] " + __0); return false; }
    private static bool LogObject(object __0) { Status.Log("[melon] " + __0); return false; }

    private static void DumpModPaths()
    {
        try
        {
            var globals = Type.GetType("g, Assembly-CSharp", throwOnError: true);
            var manager = globals.GetProperty("mod", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (manager == null) { Status.Log("mod path dump: g.mod is null"); return; }

            var type = manager.GetType();
            Status.Log("mod path dump: manager type = " + type.FullName);
            foreach (var name in new[] { "pathModExportData", "loadedModCount" })
                Status.Log($"mod path dump: {name} = {ReadMember(type, manager, name)}");

            var getRoot = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                              .FirstOrDefault(m => m.Name == "GetModPathRoot" && m.GetParameters().Length == 1);

            // 代码 Mod（Fatury）在 Init 里遍历 g.mod.GetLoadOrderData().mods 逐个
            // prefetch，每一项都会 Instantiate 一个 UI prefab。原版用 CompatApi 把这个
            // 调用重写成 GetActiveModOrder，只吐真实 Mod；我们没那层，所以必须把这个
            // 列表的真实长度和内容打出来。
            DumpLoadOrder(type, manager);

            if (getRoot == null) { Status.Log("mod path dump: GetModPathRoot not found"); return; }

            // q9CYCo = Fatury，B98Qea = 原版代码里另一个实际出现的 ID
            foreach (var id in new[] { "q9CYCo", "B98Qea" })
            {
                try
                {
                    var value = getRoot.Invoke(manager, new object[] { id });
                    Status.Log($"mod path dump: GetModPathRoot({id}) = [{value}]");
                }
                catch (Exception e)
                {
                    var inner = e is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : e;
                    Status.Log($"mod path dump: GetModPathRoot({id}) threw {inner.GetType().Name}: {inner.Message}");
                }
            }
        }
        catch (Exception e)
        {
            Status.Log("mod path dump failed: " + e);
        }
    }

    private static void DumpLoadOrder(Type type, object manager)
    {
        try
        {
            var exportPath = type.GetProperty("pathModExportData", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            Status.Log($"load order: pathModExportData property = [{exportPath}]");
            var allModPaths = ReadMember(type, manager, "allModPaths");
            if (allModPaths == null) Status.Log("load order: allModPaths = (null)");
            else
            {
                var countProp = allModPaths.GetType().GetProperty("Count", BindingFlags.Public | BindingFlags.Instance);
                var item = allModPaths.GetType().GetMethod("get_Item", new[] { typeof(int) });
                var pathCount = countProp != null ? (int)countProp.GetValue(allModPaths) : -1;
                Status.Log($"load order: allModPaths.Count = {pathCount}");
                if (item != null)
                    for (var i = 0; i < Math.Min(pathCount, 5); i++)
                    {
                        var entry = item.Invoke(allModPaths, new object[] { i });
                        var entryType = entry?.GetType();
                        var t1 = entry == null ? null : ReadMember(entryType!, entry, "t1");
                        var t2 = entry == null ? null : ReadMember(entryType!, entry, "t2");
                        Status.Log($"load order:   path[{i}] t1=[{t1}] t2=[{t2}]");
                    }
            }

            var getLoadOrder = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                                   .FirstOrDefault(m => m.Name == "GetLoadOrderData" && m.GetParameters().Length == 0);
            if (getLoadOrder == null) { Status.Log("load order: GetLoadOrderData not found"); return; }

            var data = getLoadOrder.Invoke(manager, null);
            if (data == null) { Status.Log("load order: GetLoadOrderData returned null"); return; }

            var mods = data.GetType().GetProperty("mods", BindingFlags.Public | BindingFlags.Instance)?.GetValue(data)
                       ?? data.GetType().GetField("mods", BindingFlags.Public | BindingFlags.Instance)?.GetValue(data);
            if (mods == null) { Status.Log("load order: mods is null"); return; }

            // Il2CppSystem.Collections.Generic.List 不实现非泛型 IList，只能走 Count + get_Item。
            var countProperty = mods.GetType().GetProperty("Count", BindingFlags.Public | BindingFlags.Instance);
            var indexer = mods.GetType().GetMethod("get_Item", new[] { typeof(int) });
            if (countProperty == null || indexer == null)
            {
                Status.Log($"load order: mods type {mods.GetType().FullName} has no Count/get_Item");
                return;
            }

            var count = (int)countProperty.GetValue(mods);
            Status.Log($"load order: GetLoadOrderData().mods.Count = {count}  <== Fatury prefetch iterations");
            for (var i = 0; i < Math.Min(count, 12); i++)
            {
                var item = indexer.Invoke(mods, new object[] { i });
                if (item == null) { Status.Log($"load order:   [{i}] (null)"); continue; }
                var itemType = item.GetType();
                Status.Log($"load order:   [{i}] modFolderName=[{ReadMember(itemType, item, "modFolderName")}]" +
                           $" isLoad={ReadMember(itemType, item, "isLoad")}");
            }
            if (count > 12) Status.Log($"load order:   ... {count - 12} more");
        }
        catch (Exception e)
        {
            var inner = e is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : e;
            Status.Log($"load order dump failed: {inner.GetType().Name}: {inner.Message}");
        }
    }

    private static object ReadMember(Type type, object instance, string name)
    {
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (property != null) return property.GetValue(instance);
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
        return field?.GetValue(instance);
    }
}
