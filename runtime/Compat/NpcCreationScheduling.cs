using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;

namespace GGBH.Compat;

/// <summary>
/// Runs Mod NPC injection after the vanilla world NPCs exist.
///
/// WorldSpecialModNpcAddWorld.InitNpc resolves luck rows through ConfRoleCreateFeature while the
/// world is still being built; calling it that early intermittently null-references and aborts the
/// whole batch. The reference manager solves this purely by scheduling (see its
/// NpcCreationScheduling): during WorldMgr.CreateWorld the call is deferred, then replayed once the
/// base NPC pass has finished. Same approach here, so a missing/incomplete row no longer wipes out
/// every Mod NPC.
/// </summary>
internal static class NpcCreationScheduling
{
    private static IntPtr creatingWorld;
    private static WorldSpecialModNpcAddWorld? pending;

    internal static void Install()
    {
        try
        {
            var harmony = new Harmony("GGBH.Bridge.NpcCreation");
            var create = AccessTools.Method(typeof(WorldMgr), "CreateWorld");
            var destroy = AccessTools.Method(typeof(WorldMgr), "Destroy");
            var initNpc = AccessTools.Method(typeof(WorldSpecialModNpcAddWorld), "InitNpc");
            if (create == null || initNpc == null)
            {
                GameApi.Log("npc scheduling: target methods missing");
                return;
            }
            harmony.Patch(create, prefix: new HarmonyMethod(typeof(NpcCreationScheduling), nameof(BeginCreation)) { priority = Priority.First });
            if (destroy != null) harmony.Patch(destroy, prefix: new HarmonyMethod(typeof(NpcCreationScheduling), nameof(CancelCreation)) { priority = Priority.First });
            harmony.Patch(initNpc, prefix: new HarmonyMethod(typeof(NpcCreationScheduling), nameof(WaitForBaseNpcs)) { priority = Priority.First });

            // The last callback of CreateWorld is the point where vanilla NPC data is ready.
            var tail = FindCreateWorldTail();
            if (tail != null)
                harmony.Patch(tail, postfix: new HarmonyMethod(typeof(NpcCreationScheduling), nameof(AfterBaseNpcs)) { priority = Priority.Last });
            GameApi.Log("npc scheduling installed; CreateWorldTail=" + (tail != null));
        }
        catch (Exception e) { GameApi.Log("npc scheduling failed: " + e.GetType().FullName + ": " + e.Message); }
    }

    private static MethodBase? FindCreateWorldTail()
    {
        foreach (var nested in typeof(WorldMgr).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
        foreach (var method in nested.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
        {
            if (method.Name == "<CreateWorld>b__5" && method.GetParameters().Length == 0) return method;
        }
        return null;
    }

    private static void BeginCreation(WorldMgr __instance)
    {
        creatingWorld = __instance == null ? IntPtr.Zero : __instance.Pointer;
        pending = null;
    }

    private static void CancelCreation(WorldMgr __instance)
    {
        if (__instance != null && creatingWorld == __instance.Pointer)
        {
            creatingWorld = IntPtr.Zero;
            pending = null;
        }
    }

    private static bool WaitForBaseNpcs(WorldSpecialModNpcAddWorld __instance)
    {
        if (creatingWorld == IntPtr.Zero) return true;
        var world = g.world;
        if (world == null || world.Pointer != creatingWorld) return true;
        pending = __instance;
        GameApi.Log("npc scheduling: deferred Mod NPC creation until base NPC data is ready");
        return false;
    }

    private static void AfterBaseNpcs()
    {
        if (creatingWorld == IntPtr.Zero) return;
        var worldPointer = creatingWorld;
        var queued = pending;
        creatingWorld = IntPtr.Zero;
        pending = null;
        if (queued == null) return;
        var world = g.world;
        if (world == null || world.Pointer != worldPointer) return;
        try
        {
            GameApi.Log("npc scheduling: base NPCs ready, running Mod NPC creation");
            queued.InitNpc();
        }
        catch (Exception e) { GameApi.Log("npc scheduling: deferred InitNpc failed: " + e.GetType().Name + ": " + e.Message); }
    }
}
