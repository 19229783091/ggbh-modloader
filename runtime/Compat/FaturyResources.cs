using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Common;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using UnityEngine.UI;
using UObject = UnityEngine.Object;
using IType = Il2CppSystem.Type;

namespace GGBH.Compat;

// Android resource boundary adapter, reconstructed from the observed original contracts.
internal static class FaturyResources
{
    private delegate bool Prefetched(ref UObject value, string path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr NativeResourceLoad(IntPtr manager, IntPtr path, byte autoLanguage, IntPtr methodInfo);

    private sealed record Result(IntPtr Source, UObject Value);
    private static Func<UObject, string, IType, UObject>? apply;
    private static Prefetched? prefetch;
    private static IDictionary? resources;
    private static readonly Dictionary<string, Result> results = new();
    private static readonly Dictionary<string, Sprite> images = new();
    private static Harmony? harmony;
    private static NativeResourceLoad? originalResource;
    private static NativeResourceLoad? originalSpriteResource;
    private static IntPtr resourceTarget;
    private static IntPtr spriteResourceTarget;
    private static int nativeApplied;
    private static readonly bool DebugTrace = Environment.GetEnvironmentVariable("GGBH_FATURY_DEBUG") == "1";
    [ThreadStatic] private static int templateDepth;

    internal static bool Handles(string path) => apply != null && resources != null
        && templateDepth == 0 && path != null && resources.Contains(path);

    [DllImport("ggbhbridge", EntryPoint = "ggbh_mod_hook")]
    private static extern IntPtr HookNative(IntPtr target, IntPtr replace, out IntPtr origin);

    [DllImport("ggbhbridge", EntryPoint = "ggbh_mod_unhook")]
    private static extern int UnhookNative(IntPtr target);

    internal static void Install(Assembly assembly)
    {
        if (assembly.GetName().Name != "Fatury" || harmony != null) return;
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var late = assembly.GetType("Fatury.ResLateLoadPatch", true)!.GetMethod("Postfix", flags)!;
        var early = assembly.GetType("Fatury.ResLoadPatch", true)!.GetMethod("Prefix", flags)!;
        var dictionary = assembly.GetType("Fatury.zwE", true)!.GetField("CwL", flags)!.GetValue(null) as IDictionary
            ?? throw new InvalidOperationException("Fatury resource index is not IDictionary");
        var candidateApply = late.CreateDelegate<Func<UObject, string, IType, UObject>>();
        var candidatePrefetch = early.CreateDelegate<Prefetched>();
        var load = typeof(ResMgr).GetMethods().Single(m => m.Name == "Load" && !m.IsGenericMethod
            && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(string), typeof(bool) }));
        var asyncLoad = AccessTools.Method(typeof(ResMgr), "LoadAsync", new[] { typeof(string), typeof(Il2CppSystem.Action<UObject>) });
        var portrait = AccessTools.Method(typeof(PortraitModel), "CheckDynBodyExists", new[] { typeof(PortraitModelData) });
        var loading = AccessTools.Method(typeof(UILoadingBig), "Init", Type.EmptyTypes);
        var candidate = new Harmony("GGBH.Bridge.FaturyResources");
        apply = candidateApply; prefetch = candidatePrefetch; resources = dictionary;
        var patched = 0;
        try
        {
            candidate.Patch(load, postfix: new HarmonyMethod(typeof(FaturyResources), nameof(Loaded)) { priority = 0 });
            patched++;
            if (asyncLoad != null) { candidate.Patch(asyncLoad, prefix: new HarmonyMethod(typeof(FaturyResources), nameof(LoadingAsync)) { priority = 0 }); patched++; }
            if (portrait != null) { candidate.Patch(portrait, prefix: new HarmonyMethod(typeof(FaturyResources), nameof(SelectingPortrait))); patched++; }
            if (loading != null) { candidate.Patch(loading, postfix: new HarmonyMethod(typeof(FaturyResources), nameof(LoadingShown)) { priority = 0 }); patched++; }
            harmony = candidate;
            GameApi.Log($"Fatury resource adapter installed; indexed paths={resources.Count}; managed patches={patched}"
                + (asyncLoad == null ? "; LoadAsync missing" : "") + (portrait == null ? "; CheckDynBodyExists missing" : "")
                + (loading == null ? "; UILoadingBig.Init missing" : ""));
            LogIndexSample();
            InstallNativeRoute();
        }
        catch (Exception e)
        {
            candidate.UnpatchAll(candidate.Id); apply = null; prefetch = null; resources = null;
            results.Clear(); images.Clear();
            GameApi.Log("Fatury resource adapter failed: " + e);
            throw;
        }
    }

    private static void LogIndexSample()
    {
        if (resources == null) return;
        var n = 0;
        foreach (var key in resources.Keys)
        {
            if (n++ >= 8) break;
            if (key is string s && (s.Contains("Portrait") || s.Contains("Artifact")))
                GameApi.Log("Fatury index sample: " + s);
        }
        foreach (var key in resources.Keys)
            if (key is string s && s.StartsWith("Game/Portrait", StringComparison.Ordinal))
            { GameApi.Log("Fatury index has portrait entry: " + s); return; }
        GameApi.Log("Fatury index has NO Game/Portrait entries (prefetch may not have run)");
    }

    /// <summary>
    /// 原版拦的是泛型 ResMgr.Load&lt;T&gt; 的 native 方法指针；立绘走这条路径，
    /// 托管非泛型后处理覆盖不到。这里按原版做法读 method-info 首字段拿真实入口再 detour。
    /// </summary>
    private static void InstallNativeRoute()
    {
        if (resourceTarget != IntPtr.Zero) return;
        var definition = typeof(ResMgr).GetMethods().Single(m => m.Name == "Load"
            && m.IsGenericMethodDefinition && m.GetParameters().Length == 2);
        var field = Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(definition.MakeGenericMethod(typeof(UObject)));
        if (field == null) throw new MissingFieldException("ResMgr.Load<Object> method-info pointer field");
        var methodInfo = (IntPtr)field.GetValue(null)!;
        if (methodInfo == IntPtr.Zero) throw new InvalidOperationException("ResMgr.Load<Object> method-info is null");
        var target = Marshal.ReadIntPtr(methodInfo);
        if (target == IntPtr.Zero) throw new InvalidOperationException("ResMgr.Load<Object> native pointer is null");
        var detour = Marshal.GetFunctionPointerForDelegate(NativeRouteDelegate);
        var hooked = HookNative(target, detour, out var origin);
        if (hooked == IntPtr.Zero || origin == IntPtr.Zero)
            throw new InvalidOperationException($"DobbyHook ResMgr.Load<Object> failed @0x{target:x}");
        originalResource = Marshal.GetDelegateForFunctionPointer<NativeResourceLoad>(origin);
        resourceTarget = target;
        try { InstallSpriteRoute(definition); }
        catch (Exception e) { GameApi.Log("ResMgr.Load<Sprite> detour unavailable; shared Object route remains active: " + e); }
        GameApi.Log($"Fatury native resource routes installed; Object=0x{target:x}; Sprite=0x{spriteResourceTarget:x}");
    }

    private static void InstallSpriteRoute(MethodInfo definition)
    {
        if (spriteResourceTarget != IntPtr.Zero) return;
        var field = Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(definition.MakeGenericMethod(typeof(Sprite)));
        if (field == null) throw new MissingFieldException("ResMgr.Load<Sprite> method-info pointer field");
        var methodInfo = (IntPtr)field.GetValue(null)!;
        if (methodInfo == IntPtr.Zero) throw new InvalidOperationException("ResMgr.Load<Sprite> method-info is null");
        var target = Marshal.ReadIntPtr(methodInfo);
        if (target == IntPtr.Zero) throw new InvalidOperationException("ResMgr.Load<Sprite> native pointer is null");
        if (target == resourceTarget)
        {
            spriteResourceTarget = target;
            GameApi.Log($"ResMgr.Load<Sprite> shares native entry with Load<Object>: 0x{target:x}; shared detour covers both specializations");
            return;
        }
        var hooked = HookNative(target, Marshal.GetFunctionPointerForDelegate(SpriteNativeRouteDelegate), out var origin);
        if (hooked == IntPtr.Zero || origin == IntPtr.Zero)
            throw new InvalidOperationException($"DobbyHook ResMgr.Load<Sprite> failed @0x{target:x}");
        originalSpriteResource = Marshal.GetDelegateForFunctionPointer<NativeResourceLoad>(origin);
        spriteResourceTarget = target;
    }

    private static readonly NativeResourceLoad NativeRouteDelegate = ResourceNative;
    private static readonly NativeResourceLoad SpriteNativeRouteDelegate = SpriteResourceNative;

    private static IntPtr SpriteResourceNative(IntPtr manager, IntPtr path, byte autoLanguage, IntPtr methodInfo)
    {
        try
        {
            var text = path == IntPtr.Zero ? null : IL2CPP.Il2CppStringToManaged(path);
            if (text != null && BundleRoute.TryLoadResource(text, true, out var resource) && resource != null)
            {
                var sprite = resource.TryCast<Sprite>();
                if (sprite != null)
                {
                    GameApi.Log($"Mod bundle sprite returned: {text}; size={sprite.texture?.width}x{sprite.texture?.height}; texture={sprite.texture != null}");
                    return IL2CPP.Il2CppObjectBaseToPtr(sprite);
                }
                GameApi.Log($"Mod bundle sprite path returned non-Sprite: {text}; actual={resource.GetType().FullName}");
            }
            var result = originalSpriteResource!(manager, path, autoLanguage, methodInfo);
            if (text != null && text.Contains("657830", StringComparison.OrdinalIgnoreCase))
                GameApi.Log($"ResMgr.Load<Sprite> original returned: {text}; null={result == IntPtr.Zero}");
            return result;
        }
        catch (Exception e)
        {
            GameApi.Log("ResMgr.Load<Sprite> route failed: " + e);
            return originalSpriteResource!(manager, path, autoLanguage, methodInfo);
        }
    }

    private static IntPtr ResourceNative(IntPtr manager, IntPtr path, byte autoLanguage, IntPtr methodInfo)
    {
        var original = originalResource!;
        var called = false;
        var result = IntPtr.Zero;
        try
        {
            var text = path == IntPtr.Zero ? null : IL2CPP.Il2CppStringToManaged(path);
            var requested = RequestedType(methodInfo);
            var spriteRequested = requested?.FullName == "UnityEngine.Sprite";
            if (text != null && BundleRoute.TryLoadResource(text, spriteRequested, out var modResource) && modResource != null)
            {
                if (DebugTrace || text.Contains("657830", StringComparison.OrdinalIgnoreCase))
                    GameApi.Log($"Mod bundle native resource returned: {text}; requested={requested?.FullName}; actual={modResource.GetType().FullName}");
                return IL2CPP.Il2CppObjectBaseToPtr(modResource);
            }
            if (text != null && TryPrefetch(text, requested, out var prefetched))
            {
                if (nativeApplied++ < 5 || DebugTrace) GameApi.Log("Fatury prefetch hit: " + text);
                return IL2CPP.Il2CppObjectBaseToPtr(prefetched);
            }
            result = original(manager, path, autoLanguage, methodInfo);
            called = true;
            if (text == null || !Handles(text)) return result;
            var value = result == IntPtr.Zero ? null : new UObject(result);
            var applied = Apply(value!, text, requested);
            if (nativeApplied++ < 5 || DebugTrace) GameApi.Log("Fatury native apply: " + text);
            return IL2CPP.Il2CppObjectBaseToPtr(applied);
        }
        catch (Exception e)
        {
            GameApi.Log("Fatury native route failed: " + e.Message);
            return called ? result : original(manager, path, autoLanguage, methodInfo);
        }
    }

    private static IType? RequestedType(IntPtr methodInfo)
    {
        if (methodInfo == IntPtr.Zero) return null;
        var type = IL2CPP.il2cpp_type_get_object(IL2CPP.il2cpp_method_get_return_type(methodInfo));
        return type == IntPtr.Zero ? null : new IType(type);
    }

    private static UObject Requested(UObject value, IType type)
    {
        if (value != null && type.FullName is "UnityEngine.Texture2D" or "UnityEngine.Texture")
        {
            var sprite = value.TryCast<Sprite>();
            if (sprite != null) return sprite.texture;
        }
        return value;
    }

    internal static bool TryPrefetch(string path, IType? requested, out UObject value)
    {
        value = null!;
        if (!Handles(path)) return false;
        var type = requested ?? Il2CppType.Of<UObject>();
        var key = path + "|" + type.FullName;
        if (results.TryGetValue(key, out var cached) && cached.Value != null) { value = cached.Value; return true; }
        if (images.TryGetValue(path, out var image) && image != null
            && type.FullName is "UnityEngine.Object" or "UnityEngine.Sprite" or "UnityEngine.Texture" or "UnityEngine.Texture2D")
        { value = Requested(image, type); return true; }
        return !prefetch!(ref value, path);
    }

    internal static UObject Apply(UObject value, string path, IType? requested = null, bool runPrefetch = false)
    {
        if (!Handles(path)) return value;
        var type = requested ?? Il2CppType.Of<UObject>();
        var key = path + "|" + type.FullName;
        var source = IL2CPP.Il2CppObjectBaseToPtr(value);
        if (results.TryGetValue(key, out var cached) && cached.Value != null
            && (cached.Source == source || cached.Value.Pointer == source)) return cached.Value;
        var replacement = value;
        if (!runPrefetch || prefetch!(ref replacement, path)) replacement = apply!(replacement, path, type);
        var sprite = replacement?.TryCast<Sprite>();
        if (sprite != null) images[path] = sprite;
        replacement = Requested(replacement!, type);
        if (replacement != null) results[key] = new Result(source, replacement);
        return replacement;
    }

    private static void Loaded(string __0, ref UObject __result) => __result = Apply(__result, __0);
    private static bool LoadingAsync(string __0, ref Il2CppSystem.Action<UObject> __1)
    {
        if (!Handles(__0) || __1 == null) return true;
        if (TryPrefetch(__0, null, out var value)) { __1.Invoke(value); return false; }
        var path = __0; var original = __1;
        __1 = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<UObject>>((Action<UObject>)(value => original.Invoke(Apply(value, path))));
        return true;
    }
    private static bool SelectingPortrait(PortraitModelData __0, ref bool __result)
    {
        if (__0 == null) return true;
        var dress = PortraitModel.GetDressIdBySafe(__0.body, "yifu", __0.sex);
        var path = (__0.sex == 1 ? "Man" : "Woman") + "/Body/" + dress;
        if (!Handles("Game/Portrait/" + path) || Handles("Game/PortraitDynamic/" + path)) return true;
        __result = false; return false;
    }
    private static void LoadingShown(UILoadingBig __instance)
    {
        for (var i = 0; i < __instance.transform.childCount; i++)
        {
            var child = __instance.transform.GetChild(i);
            if (child.name != "Image" || !child.gameObject.activeSelf) continue;
            var image = child.GetComponent<Image>();
            if (image == null || image.sprite == null) continue;
            if (__instance.goBgRoot != null) __instance.goBgRoot.SetActive(false);
            break;
        }
    }
    internal static T LoadTemplate<T>(string path) where T : UObject
    {
        templateDepth++;
        try { return g.res.Load<T>(path, true); }
        finally { templateDepth--; }
    }
}
