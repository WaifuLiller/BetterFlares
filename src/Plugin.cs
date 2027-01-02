using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace BetterFlares
{
    // Longer, brighter, cooling IR flares, which decoy harder between the missile and the aircraft.
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "local.betterflares";
        public const string PluginName = "Better Flares";
        public const string PluginVersion = "1.0.3";

        internal static ManualLogSource Log;
        private Harmony harmony;
        private UnityEngine.GameObject host;

        private static readonly Type[] Patches =
        {
            typeof(FlareBurnPatch),
            typeof(FlareCoolPatch),
#if !PUBLIC_BUILD
            typeof(FlareKeepPatch),
            typeof(FlareHeatPickPatch),
            typeof(FlareBetweenPatch),
            typeof(FlareLingerPatch),
#endif
            typeof(AngelWingsPatch),
            typeof(AngelWingsHeatPatch),
            typeof(FlareFillPatch),
            typeof(FlareAttachPatch),
            typeof(FlareRefillPatch),
            typeof(FlareThrowPatch),
            typeof(FlareLookPatch),
            typeof(FlareFramePatch)
        };

        private void Awake()
        {
            Log = Logger;
            TakeOver();
            FlareHeat.Settings = new FlareSettings(Config);
            host = new UnityEngine.GameObject("BetterFlares.Look") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<FlareLook>();
            harmony = new Harmony(PluginGuid);
            int applied = Compat.PatchEach(harmony);
            Compat.Report();
            Log.LogInfo(PluginName + " " + PluginVersion + " loaded (" + applied + "/" + Patches.Length + " patches).");
        }

        // Loaded by ScriptEngine over a copy already running (an earlier build, or one in BepInEx\plugins): remove that
        // copy's patches, so every change applies once.
        private void TakeOver()
        {
            Harmony.UnpatchID(PluginGuid);
            foreach (BaseUnityPlugin other in UnityEngine.Resources.FindObjectsOfTypeAll<BaseUnityPlugin>())
            {
                if (other == null || other == this || other.Info == null || other.Info.Metadata.GUID != PluginGuid) continue;
                Log.LogInfo("Taking over from the Better Flares already running.");
                DestroyImmediate(other);   // now: at the end of the frame its OnDestroy would also remove this copy's patches (same id)
            }
        }

        // Unloaded for a hot reload: leave the game as it was.
        private void OnDestroy()
        {
            harmony?.UnpatchSelf();
            FlareLoad.Restore();
            if (host != null) DestroyImmediate(host);   // brings back the game's own look
            foreach (AngelWingsProgram program in UnityEngine.Resources.FindObjectsOfTypeAll<AngelWingsProgram>())
                if (program != null) Destroy(program);
        }
    }

    internal static class PatchGuard
    {
        private static readonly HashSet<string> reported = new HashSet<string>(StringComparer.Ordinal);

        public static void Report(string site, Exception error)
        {
            bool first;
            lock (reported) first = reported.Add(site);
            if (first)
                Plugin.Log?.LogWarning("[" + site + "] patch body failed; further reports from this site are suppressed: " + error);
        }
    }
}
