using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace BetterFlares
{
    // A startup report for game updates (the Unity 6 move): the engine and runtime, each Harmony patch applied one at
    // a time (a missing target fails only its own patch, and is named), and every game member the mod reaches by name.
    // Lines start "Better Flares COMPAT"; anything broken says "MISSING" or "FAILED", with a count at the end.
    internal static class Compat
    {
        // Patches one class at a time, so one broken target does not stop the rest. Returns how many applied.
        internal static int PatchEach(Harmony harmony)
        {
            int ok = 0, failed = 0;
            foreach (Type t in AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly))
            {
                if (t.GetCustomAttributes(typeof(HarmonyPatch), true).Length == 0) continue;
                try
                {
                    var made = harmony.CreateClassProcessor(t).Patch();
                    if (made == null || made.Count == 0) { failed++; Plugin.Log.LogWarning($"Better Flares COMPAT: patch {t.Name} FAILED: nothing patched"); }
                    else ok++;
                }
                catch (Exception e)
                {
                    failed++;
                    Exception inner = e.InnerException ?? e;
                    Plugin.Log.LogWarning($"Better Flares COMPAT: patch {t.Name} FAILED: {inner.GetType().Name}: {inner.Message}");
                }
            }
            Plugin.Log.LogInfo($"Better Flares COMPAT: {ok} patches applied, {failed} failed");
            return ok;
        }

        // Game fields/properties the mod uses (most are private, reached through the publicized assembly, so a rename
        // breaks the patch body at run time rather than at build time): type, then its members.
        private static readonly (string type, string[] fields)[] Fields =
        {
            ("IRFlare", new[] { "burnTime", "flareParticles", "smokeParticles", "flareLight", "velocity", "IR", "emitFrequency", "aircraft" }),
#if !PUBLIC_BUILD
            ("IRSeeker", new[] { "flareRejectionCurrent", "IRTarget", "dazzleAmount", "missile", "targetUnit" }),
#endif
            ("IRSource", new[] { "intensity", "flare", "transform" }),
            ("Unit", new[] { "IRSources", "disabled" }),
#if !PUBLIC_BUILD
            ("Missile", new[] { "targetID" }),
#endif
            ("FlareEjector", new[] { "ejectionPoints", "flarePrefab", "ammo", "ejectionVelocity", "ejectionGrouping", "maxAmmo", "lastEjectionTime", "ejectionSound", "ejectionVolume" }),
            ("Aircraft", new[] { "partsWithAero", "engines", "radarAlt", "definition" }), ("UnitDefinition", new[] { "width", "jsonKey" }),
            ("PhysicsLayers", new[] { "StaticsMask" }),
            ("AeroPart", new[] { "WingArea", "LiftNormal", "CenterOfLift" }),
        };

        // Game methods: patch targets (string names and nameof), then ones the patch bodies call.
        private static readonly (string type, string method)[] Methods =
        {
            ("IRFlare", "LaunchFlare"), ("IRFlare", "Update"), ("IRFlare", "CheckFlareDistance"),
#if !PUBLIC_BUILD
            ("Unit", "GetIRSource"), ("Unit", "AddIRSource"), ("IRSeeker", "IRSeeker_OnTargetFlare"), ("IRSeeker", "IRLockCheck"),
            ("IRSeeker", "AspectCoef"), ("IRSeeker", "RangeCoef"), ("IRSeeker", "BackgroundBrightness"), ("IRSeeker", "LoseLock"),
#else
            ("Unit", "AddIRSource"), ("Unit", "RemoveIRSource"),
#endif
            ("FlareEjector", "Fire"), ("FlareEjector", "Awake"), ("FlareEjector", "Rearm"), ("Countermeasure", "AttachToUnit"), ("Spawner", "SpawnLocal"), ("CountermeasureManager", "UpdateHUD"),
            ("FastMath", "NormalizedDirection"), ("FastMath", "Distance"), ("FastMath", "OutOfRange"),
            ("GlobalPositionExtensions", "GlobalPosition"), ("CameraStateManager", "LateUpdate"), ("LevelInfo", "GetWind"), ("LevelInfo", "GetActiveDirectLight"), ("LevelInfo", "GetVolumetricCloudWeather"),
            ("UnitPart", "IsDetached"),
            ("Aircraft", "CockpitRB"), ("Unit", "GetMass"), ("RotorShaft", "GetRPMRatio"), ("GameManager", "GetLocalAircraft"), ("LevelInfo", "GetAirDensity"), ("GlobalPositionExtensions", "ToGlobalPosition"),
        };

        internal static void Report()
        {
            int missing = 0;
            try
            {
                Assembly game = typeof(IRFlare).Assembly;
                bool mono = Type.GetType("Mono.Runtime") != null;
                Plugin.Log.LogInfo($"Better Flares COMPAT: Unity {Application.unityVersion}, {(mono ? "Mono" : "NOT Mono (IL2CPP?)")}, "
                    + $"{game.GetName().Name} {game.ManifestModule.ModuleVersionId}, game {Application.version}, "
                    + $"Rigidbody.linearVelocity {(typeof(Rigidbody).GetProperty("linearVelocity") != null ? "present (Unity 6 physics names)" : "absent")}");

                foreach (var (typeName, fields) in Fields)
                {
                    Type t = AccessTools.TypeByName(typeName);
                    if (t == null) { missing++; Plugin.Log.LogWarning($"Better Flares COMPAT: type {typeName} MISSING"); continue; }
                    foreach (string f in fields)
                        if (AccessTools.Field(t, f) == null && AccessTools.Property(t, f) == null)
                        { missing++; Plugin.Log.LogWarning($"Better Flares COMPAT: field {typeName}.{f} MISSING"); }
                }

                foreach (var (typeName, method) in Methods)
                {
                    Type t = AccessTools.TypeByName(typeName);
                    // By name only: several of these are overloaded, where AccessTools.Method would throw.
                    if (t == null || AccessTools.FirstMethod(t, m => m.Name == method) == null)
                    { missing++; Plugin.Log.LogWarning($"Better Flares COMPAT: method {typeName}.{method} MISSING"); }
                }
            }
            catch (Exception e) { missing++; Plugin.Log.LogWarning("Better Flares COMPAT: report failed: " + e); }
            Plugin.Log.LogInfo(missing == 0 ? "Better Flares COMPAT: all game fields and methods found"
                                            : $"Better Flares COMPAT: {missing} game field(s)/method(s) MISSING (see above)");
        }
    }
}
