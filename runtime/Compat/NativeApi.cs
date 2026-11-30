using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using UnityEngine.Video;

namespace GGBH.Compat;

public static class NativeApi
{
    // Cdecl uses the platform ARM64 C ABI. Unity icalls are direct functions,
    // without a trailing IL2CPP MethodInfo*. Native bool is exactly one byte.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SelfCall(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void BoolSetter(IntPtr self, [MarshalAs(UnmanagedType.I1)] bool value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void IntSetter(IntPtr self, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PtrSetter(IntPtr self, IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr PtrGetter(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void VolumeSetter(IntPtr self, ushort track, float volume);
    private static class Binding<T> where T : Delegate
    {
        private static readonly Dictionary<string, T> Cache = new(StringComparer.Ordinal);
        public static T Get(string name)
        {
            lock (Cache)
            {
                if (Cache.TryGetValue(name, out var value)) return value;
                var pointer = IL2CPP.il2cpp_resolve_icall(name);
                if (pointer == IntPtr.Zero) throw new MissingMethodException("Unity icall: " + name);
                return Cache[name] = Marshal.GetDelegateForFunctionPointer<T>(pointer);
            }
        }
    }
    private static IntPtr Self(Il2CppObjectBase self) => IL2CPP.Il2CppObjectBaseToPtrNotNull(self);
    public static void VideoPlay(VideoPlayer self) => Binding<SelfCall>.Get("UnityEngine.Video.VideoPlayer::Play")(Self(self));
    public static void VideoSetPlayOnAwake(VideoPlayer self, bool value) => Binding<BoolSetter>.Get("UnityEngine.Video.VideoPlayer::set_playOnAwake")(Self(self), value);
    public static void VideoSetIsLooping(VideoPlayer self, bool value) => Binding<BoolSetter>.Get("UnityEngine.Video.VideoPlayer::set_isLooping")(Self(self), value);
    public static void VideoSetRenderMode(VideoPlayer self, VideoRenderMode value) => Binding<IntSetter>.Get("UnityEngine.Video.VideoPlayer::set_renderMode")(Self(self), (int)value);
    public static void VideoSetTargetTexture(VideoPlayer self, RenderTexture? value) => Binding<PtrSetter>.Get("UnityEngine.Video.VideoPlayer::set_targetTexture")(Self(self), IL2CPP.Il2CppObjectBaseToPtr(value!));
    public static RenderTexture? VideoGetTargetTexture(VideoPlayer self)
    {
        var ptr = Binding<PtrGetter>.Get("UnityEngine.Video.VideoPlayer::get_targetTexture")(Self(self));
        return ptr == IntPtr.Zero ? null : new RenderTexture(ptr);
    }
    public static void VideoSetAudioOutputMode(VideoPlayer self, VideoAudioOutputMode value) => Binding<IntSetter>.Get("UnityEngine.Video.VideoPlayer::set_audioOutputMode")(Self(self), (int)value);
    public static void VideoSetUrl(VideoPlayer self, string value) => Binding<PtrSetter>.Get("UnityEngine.Video.VideoPlayer::set_url")(Self(self), IL2CPP.ManagedStringToIl2Cpp(value));
    public static void VideoSetDirectAudioVolume(VideoPlayer self, ushort track, float volume) => Binding<VolumeSetter>.Get("UnityEngine.Video.VideoPlayer::SetDirectAudioVolume")(Self(self), track, volume);
    public static void CanvasSetRenderMode(Canvas self, RenderMode value) => Binding<IntSetter>.Get("UnityEngine.Canvas::set_renderMode")(Self(self), (int)value);
    public static void AudioSourceSetPlayOnAwake(AudioSource self, bool value) => Binding<BoolSetter>.Get("UnityEngine.AudioSource::set_playOnAwake")(Self(self), value);
}
