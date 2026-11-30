using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using Il2CppInterop.Runtime.Injection;

namespace Bridge;

/// <summary>
/// 把 Il2CppInterop 的 IDetourProvider 落到 Dobby 上。
/// 签名取自 Il2CppInterop 1.5.x（Il2CppInterop.Runtime.Injection）：
///   IDetour { nint Target/Detour/OriginalTrampoline; void Apply(); T GenerateTrampoline&lt;T&gt;(); }
///   IDetourProvider { IDetour Create&lt;TDelegate&gt;(nint original, TDelegate target); }
/// </summary>
internal sealed class DobbyDetour : IDetour
{
    private readonly List<object> _keepAlive;

    internal DobbyDetour(nint target, nint detour, List<object> keepAlive)
    {
        Target = target;
        Detour = detour;
        _keepAlive = keepAlive;

        var origin = Native.Hook((IntPtr) target, (IntPtr) detour, out var o);
        if (origin == IntPtr.Zero)
            throw new InvalidOperationException($"DobbyHook failed @0x{target:x16}");
        OriginalTrampoline = (nint) o;
    }

    public nint Target { get; private set; }
    public nint Detour { get; private set; }
    public nint OriginalTrampoline { get; private set; }

    /// <summary>Dobby 在构造时已经生效，这里只做语义兼容。</summary>
    public void Apply() { }

    public T GenerateTrampoline<T>() where T : Delegate
    {
        if (OriginalTrampoline == 0)
            throw new InvalidOperationException("trampoline not ready");
        return Marshal.GetDelegateForFunctionPointer<T>((IntPtr) OriginalTrampoline);
    }

    public void Dispose()
    {
        if (Target == 0) return;
        var result = Native.Unhook((IntPtr) Target);
        if (result != 0) throw new InvalidOperationException($"native detour unhook failed rc={result} @0x{Target:x}");
        Target = 0;
        OriginalTrampoline = 0;
    }
}

internal sealed class DobbyDetourProvider : IDetourProvider
{
    // 委托必须被托管侧持有，否则 GC 回收后跳野地址
    private readonly List<object> _keepAlive = new();

    public IDetour Create<TDelegate>(nint original, TDelegate target) where TDelegate : Delegate
    {
        _keepAlive.Add(target);
        return new DobbyDetour(original, Marshal.GetFunctionPointerForDelegate(target), _keepAlive);
    }
}
