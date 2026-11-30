using System;
using System.Collections.Generic;

namespace Bridge;

internal static class CompatibilityStatus
{
    private static readonly List<string> Disabled = new();
    private static readonly object Gate = new();

    internal static void DisabledFeature(string feature, string reason)
    {
        lock (Gate) Disabled.Add(feature + ": " + reason);
        Status.Log("compat disabled: " + feature + " — " + reason);
    }

    internal static string[] Snapshot()
    {
        lock (Gate) return Disabled.ToArray();
    }
}
