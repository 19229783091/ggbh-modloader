using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Video;

namespace GGBH.Compat;

/// <summary>
/// Calls Unity engine members that this build's interop does not expose.
///
/// UnityEngine.Video.VideoPlayer here only surfaces its events; every property (source, url,
/// texture, width …) is missing, so a Mod reading them throws MissingMethodException. The engine
/// still implements them as icalls, so the address can be resolved by name and invoked natively —
/// the same technique the reference manager uses (PCGameApi.Binding + il2cpp_resolve_icall).
/// </summary>
internal static class NativeVideo
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FnPtr0(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnInt0(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate long FnLong0(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate float FnFloat0(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate double FnDouble0(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FnStr(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnSetPtr(IntPtr self, IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnSetInt(IntPtr self, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnSetFloat(IntPtr self, float value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnSetStr(IntPtr self, IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnVoid0(IntPtr self);

    private static readonly Dictionary<string, Delegate> Cache = new(StringComparer.Ordinal);

    private static T Bind<T>(string icall) where T : Delegate
    {
        if (Cache.TryGetValue(icall, out var cached)) return (T)cached;
        foreach (var name in new[] { icall, icall + "()" })
        {
            var pointer = IL2CPP.il2cpp_resolve_icall(name);
            if (pointer == IntPtr.Zero) continue;
            var created = Marshal.GetDelegateForFunctionPointer<T>(pointer);
            Cache[icall] = created;
            return created;
        }
        throw new MissingMethodException("engine icall unavailable: " + icall);
    }

    private static IntPtr Ptr(VideoPlayer self) => self == null ? IntPtr.Zero : IL2CPP.Il2CppObjectBaseToPtr(self);

    private static T? Wrap<T>(IntPtr pointer) where T : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
        => pointer == IntPtr.Zero ? null : (T)Activator.CreateInstance(typeof(T), pointer)!;

    private static string? Text(IntPtr pointer) => pointer == IntPtr.Zero ? null : IL2CPP.Il2CppStringToManaged(pointer);

    // ---- getters made reachable for Mods -------------------------------------------------
    public static Texture? VideoTexture(VideoPlayer self)
    { try { return Wrap<Texture>(Bind<FnPtr0>("UnityEngine.Video.VideoPlayer::get_texture")(Ptr(self))); } catch { return null; } }

    public static string? VideoUrl(VideoPlayer self)
    { try { return Text(Bind<FnStr>("UnityEngine.Video.VideoPlayer::get_url")(Ptr(self))); } catch { return null; } }

    public static bool VideoIsPrepared(VideoPlayer self)
    { try { return Bind<FnInt0>("UnityEngine.Video.VideoPlayer::get_isPrepared")(Ptr(self)) != 0; } catch { return false; } }

    public static bool VideoIsPlaying(VideoPlayer self)
    { try { return Bind<FnInt0>("UnityEngine.Video.VideoPlayer::get_isPlaying")(Ptr(self)) != 0; } catch { return false; } }

    public static bool VideoIsLooping(VideoPlayer self)
    { try { return Bind<FnInt0>("UnityEngine.Video.VideoPlayer::get_isLooping")(Ptr(self)) != 0; } catch { return false; } }

    public static bool VideoPlayOnAwake(VideoPlayer self)
    { try { return Bind<FnInt0>("UnityEngine.Video.VideoPlayer::get_playOnAwake")(Ptr(self)) != 0; } catch { return false; } }

    public static bool VideoSkipOnDrop(VideoPlayer self)
    { try { return Bind<FnInt0>("UnityEngine.Video.VideoPlayer::get_skipOnDrop")(Ptr(self)) != 0; } catch { return false; } }

    public static VideoSource VideoGetSource(VideoPlayer self)
    { try { return (VideoSource)Bind<FnInt0>("UnityEngine.Video.VideoPlayer::get_source")(Ptr(self)); } catch { return VideoSource.VideoClip; } }

    public static VideoRenderMode VideoGetRenderMode(VideoPlayer self)
    { try { return (VideoRenderMode)Bind<FnInt0>("UnityEngine.Video.VideoPlayer::get_renderMode")(Ptr(self)); } catch { return VideoRenderMode.APIOnly; } }

    public static uint VideoWidth(VideoPlayer self)
    { try { return (uint)Bind<FnInt0>("UnityEngine.Video.VideoPlayer::get_width")(Ptr(self)); } catch { return 0u; } }

    public static uint VideoHeight(VideoPlayer self)
    { try { return (uint)Bind<FnInt0>("UnityEngine.Video.VideoPlayer::get_height")(Ptr(self)); } catch { return 0u; } }

    public static long VideoFrame(VideoPlayer self)
    { try { return Bind<FnLong0>("UnityEngine.Video.VideoPlayer::get_frame")(Ptr(self)); } catch { return 0L; } }

    public static ulong VideoFrameCount(VideoPlayer self)
    { try { return (ulong)Bind<FnLong0>("UnityEngine.Video.VideoPlayer::get_frameCount")(Ptr(self)); } catch { return 0UL; } }

    public static float VideoFrameRate(VideoPlayer self)
    { try { return Bind<FnFloat0>("UnityEngine.Video.VideoPlayer::get_frameRate")(Ptr(self)); } catch { return 0f; } }

    public static float VideoPlaybackSpeed(VideoPlayer self)
    { try { return Bind<FnFloat0>("UnityEngine.Video.VideoPlayer::get_playbackSpeed")(Ptr(self)); } catch { return 1f; } }

    public static double VideoTime(VideoPlayer self)
    { try { return Bind<FnDouble0>("UnityEngine.Video.VideoPlayer::get_time")(Ptr(self)); } catch { return 0d; } }

    public static double VideoLength(VideoPlayer self)
    { try { return Bind<FnDouble0>("UnityEngine.Video.VideoPlayer::get_length")(Ptr(self)); } catch { return 0d; } }

    public static RenderTexture? VideoTargetTexture(VideoPlayer self)
    { try { return Wrap<RenderTexture>(Bind<FnPtr0>("UnityEngine.Video.VideoPlayer::get_targetTexture")(Ptr(self))); } catch { return null; } }

    public static Renderer? VideoTargetRenderer(VideoPlayer self)
    { try { return Wrap<Renderer>(Bind<FnPtr0>("UnityEngine.Video.VideoPlayer::get_targetMaterialRenderer")(Ptr(self))); } catch { return null; } }

    public static string? VideoTargetMaterialProperty(VideoPlayer self)
    { try { return Text(Bind<FnStr>("UnityEngine.Video.VideoPlayer::get_targetMaterialProperty")(Ptr(self))); } catch { return null; } }

    // ---- setters -------------------------------------------------------------------------
    public static void SetVideoUrl(VideoPlayer self, string value)
    { try { Bind<FnSetStr>("UnityEngine.Video.VideoPlayer::set_url")(Ptr(self), IL2CPP.ManagedStringToIl2Cpp(value ?? "")); } catch { } }

    public static void SetVideoIsLooping(VideoPlayer self, bool value)
    { try { Bind<FnSetInt>("UnityEngine.Video.VideoPlayer::set_isLooping")(Ptr(self), value ? 1 : 0); } catch { } }

    public static void SetVideoPlayOnAwake(VideoPlayer self, bool value)
    { try { Bind<FnSetInt>("UnityEngine.Video.VideoPlayer::set_playOnAwake")(Ptr(self), value ? 1 : 0); } catch { } }

    public static void SetVideoSkipOnDrop(VideoPlayer self, bool value)
    { try { Bind<FnSetInt>("UnityEngine.Video.VideoPlayer::set_skipOnDrop")(Ptr(self), value ? 1 : 0); } catch { } }

    public static void SetVideoSource(VideoPlayer self, VideoSource value)
    { try { Bind<FnSetInt>("UnityEngine.Video.VideoPlayer::set_source")(Ptr(self), (int)value); } catch { } }

    public static void SetVideoRenderMode(VideoPlayer self, VideoRenderMode value)
    { try { Bind<FnSetInt>("UnityEngine.Video.VideoPlayer::set_renderMode")(Ptr(self), (int)value); } catch { } }

    public static void SetVideoPlaybackSpeed(VideoPlayer self, float value)
    { try { Bind<FnSetFloat>("UnityEngine.Video.VideoPlayer::set_playbackSpeed")(Ptr(self), value); } catch { } }

    public static void SetVideoTargetTexture(VideoPlayer self, RenderTexture? value)
    { try { Bind<FnSetPtr>("UnityEngine.Video.VideoPlayer::set_targetTexture")(Ptr(self), value == null ? IntPtr.Zero : IL2CPP.Il2CppObjectBaseToPtr(value)); } catch { } }

    public static void VideoPrepare(VideoPlayer self)
    { try { Bind<FnVoid0>("UnityEngine.Video.VideoPlayer::Prepare")(Ptr(self)); } catch { } }

    public static void VideoPlay(VideoPlayer self)
    { try { Bind<FnVoid0>("UnityEngine.Video.VideoPlayer::Play")(Ptr(self)); } catch { } }

    public static void VideoPause(VideoPlayer self)
    { try { Bind<FnVoid0>("UnityEngine.Video.VideoPlayer::Pause")(Ptr(self)); } catch { } }

    public static void VideoStop(VideoPlayer self)
    { try { Bind<FnVoid0>("UnityEngine.Video.VideoPlayer::Stop")(Ptr(self)); } catch { } }
}
