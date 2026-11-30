using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace BridgeCompatProbes;

public sealed class InjectedProbe : MonoBehaviour
{
    public static int Calls;
    public InjectedProbe(IntPtr pointer) : base(pointer) { }
    public int Add(int value) { Calls++; return value + 7; }
}

public static class ProbeEntry
{
    private static readonly object Gate = new();
    private static Action _keptAction;
    private static Il2CppSystem.Action _keptNativeAction;
    private static GameObject _gameObject;
    private static InjectedProbe _component;
    private static int _delegateCalls;
    private static int _prefixCalls;
    private static int _postfixCalls;
    private static string Root => Environment.GetEnvironmentVariable("GGBH_MOD_ROOT") ?? ".";

    private static void Log(string phase, string text)
    {
        lock (Gate) File.AppendAllText(Path.Combine(Root, "compat-probes.log"),
            $"{DateTime.UtcNow:O} {phase}: {text}{Environment.NewLine}");
    }

    public static void Run(string phase)
    {
        Log(phase, "begin");
        try
        {
            switch (phase)
            {
                case "register":
                    ClassInjector.RegisterTypeInIl2Cpp<InjectedProbe>();
                    Log(phase, "registered type; native class=" + Il2CppClassPointerStore<InjectedProbe>.NativeClassPtr);
                    break;
                case "component":
                    ClassInjector.RegisterTypeInIl2Cpp<InjectedProbe>();
                    _gameObject = new GameObject("GGBH.CompatProbe");
                    _component = _gameObject.AddComponent<InjectedProbe>();
                    var result = _component.Add(5);
                    if (result != 12 || InjectedProbe.Calls != 1) throw new InvalidOperationException("managed component result mismatch");
                    Log(phase, "GameObject.AddComponent returned managed instance; Add(5)=12");
                    break;
                case "delegate":
                    _keptAction = () => _delegateCalls++;
                    _keptNativeAction = DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(_keptAction);
                    _keptNativeAction.Invoke();
                    if (_delegateCalls != 1) throw new InvalidOperationException("delegate Invoke mismatch");
                    Log(phase, "native Action.Invoke called managed target once");
                    break;
                case "harmony":
                    HarmonyProbe();
                    break;
                case "api":
                    ApiProbe();
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(phase), phase, "unknown probe phase");
            }
            Log(phase, "PASS");
        }
        catch (Exception error)
        {
            Log(phase, "FAIL " + error);
            throw;
        }
    }


    /// <summary>
    /// C 阶段 API 探针：只验已经被重写规则改写的那几类调用在真机上成立。
    /// 每项独立 try，失败汇总后一次性抛出，避免第一项挂掉就看不到其余结果。
    /// </summary>
    private static void ApiProbe()
    {
        var failures = new List<string>();

        // 1) timer cast：g.timer 是 ITimerMgr，GameApi.GetTimer() 走 Cast<TimerMgr>()
        try
        {
            var timer = GGBH.Compat.GameApi.GetTimer();
            Log("api", "timer cast ok -> " + (timer == null ? "null" : timer.GetType().FullName));
        }
        catch (Exception e) { failures.Add("timer: " + e.GetType().Name + ": " + e.Message); }

        // 2) GameObject active getter/setter：RewriteRules 把 active 改到 activeSelf/SetActive
        try
        {
            var go = new GameObject("GGBH.ApiProbe");
            go.SetActive(false); var off = go.activeSelf;
            go.SetActive(true);  var on = go.activeSelf;
            UnityEngine.Object.Destroy(go);
            if (off || !on) throw new InvalidOperationException("activeSelf mismatch " + off + "->" + on);
            Log("api", "activeSelf false->true ok (" + off + "->" + on + ")");
        }
        catch (Exception e) { failures.Add("activeSelf: " + e.GetType().Name + ": " + e.Message); }

        if (failures.Count > 0)
            throw new InvalidOperationException("api probe failures: " + string.Join("; ", failures));
        Log("api", "all api checks ok");
    }

    private static void HarmonyProbe()
    {
        var original = typeof(ModMgr).GetProperty("loadedModCount").GetMethod;
        var prefix = typeof(ProbeEntry).GetMethod(nameof(Prefix), BindingFlags.Static | BindingFlags.NonPublic);
        var postfix = typeof(ProbeEntry).GetMethod(nameof(Postfix), BindingFlags.Static | BindingFlags.NonPublic);
        var harmony = new Harmony("com.ggbh.loader.compat-probe");
        var before = g.mod.loadedModCount;
        harmony.Patch(original, new HarmonyMethod(prefix), new HarmonyMethod(postfix));
        var during = g.mod.loadedModCount;
        if (during != 4242 || _prefixCalls != 1 || _postfixCalls != 1)
            throw new InvalidOperationException($"Harmony mismatch result={during} prefix={_prefixCalls} postfix={_postfixCalls}");
        harmony.UnpatchSelf();
        var after = g.mod.loadedModCount;
        if (after != before) throw new InvalidOperationException($"unpatch mismatch before={before}, after={after}");
        Log("harmony", $"getter before={before}, patched={during}, unpatched={after}; prefix/postfix once");
    }

    private static void Prefix() { _prefixCalls++; }
    private static void Postfix(ref int __result) { _postfixCalls++; __result = 4242; }
}
