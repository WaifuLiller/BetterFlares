using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
namespace BetterFlares
{
    // Burn timing of every IR flare launched since the scene started, keyed by its heat source.
    internal static class FlareHeat
    {
        internal sealed class State
        {
            internal float Launched, Total;
#if PUBLIC_BUILD
            internal float GameBurn;   // how long the game itself lets this flare burn
            internal bool Cold, Gone;
#endif
            // The flare's look at release (after the brightness boost), so fading and flicker never compound.
            internal float BaseLight, BaseSize, Seed;
            internal bool HasLight, HasGlow;
            // The lamp's colour as the game has it, and whether it now has the simulated flare's instead.
            internal Color GameColour;
            internal float Match = 1f;
            internal bool Tinted;
            internal ParticleSystemRenderer Glow;

            // The simulated look switches the game's glow off for the flares it draws, and back on when it stops.
            internal bool Simulated => Glow != null && !Glow.enabled;
        }

        private static readonly ConditionalWeakTable<IRSource, State> flares = new ConditionalWeakTable<IRSource, State>();

        internal static FlareSettings Settings;

#if !PUBLIC_BUILD
        internal static bool KeepUntilBurnout => Settings != null && Settings.FlareHeatUntilBurnout.Value;
#endif

        internal static State Register(IRSource source, float total)
        {
            if (source == null) return null;
            State state = new State { Launched = Time.timeSinceLevelLoad, Total = total, Seed = UnityEngine.Random.Range(0f, 1000f) };
            flares.Remove(source);
            flares.Add(source, state);
            return state;
        }

        internal static bool TryGet(IRSource source, out State state)
        {
            state = null;
            return source != null && flares.TryGetValue(source, out state);
        }

        internal static float HeatOf(State state) => FlareRules.Heat(Time.timeSinceLevelLoad - state.Launched, state.Total);

#if !PUBLIC_BUILD
        // Sideness (as the game measures it) and how far the flare sits between the seeker and the aircraft.
        internal static void Geometry(Vector3 seeker, Vector3 plane, Vector3 flare, out float sideness, out float between)
        {
            Vector3 toPlane = FastMath.NormalizedDirection(seeker, plane);
            Vector3 flareToPlane = FastMath.NormalizedDirection(flare, plane);
            float dot = Vector3.Dot(toPlane, flareToPlane);
            sideness = Mathf.Clamp01(1f - Mathf.Abs(dot));
            // Only between when the flare is on the missile's side of the aircraft and not past the missile itself.
            between = (flare - plane).sqrMagnitude <= (seeker - plane).sqrMagnitude ? Mathf.Clamp01(dot) : 0f;
        }
#endif

#if PUBLIC_BUILD
        // The longer burn is for the eye only. To missiles the flare ends when the game would have ended it: its heat goes
        // out then, and a second later (when the game destroys the flare) a missile chasing it has nothing left to follow.
        internal static void EndAsInGame(IRFlare flare, IRSource source, State state)
        {
            float age = Time.timeSinceLevelLoad - state.Launched;
            if (!state.Cold && age >= state.GameBurn)
            {
                state.Cold = true;
                source.intensity = 0f;
                if (flare.aircraft != null) flare.aircraft.RemoveIRSource(source);
            }
            if (!state.Gone && age >= state.GameBurn + 1f)
            {
                state.Gone = true;
                source.transform = null;
            }
        }
#endif
    }

    // Longer-burning IR flares: scales the flare's own burn timer when it is launched. The light, glow and
    // smoke trail all run off that timer; the glow is set to loop so a short particle cycle cannot end it early.
    // Every flare is also registered so it can cool as it burns.
    [HarmonyPatch(typeof(IRFlare), nameof(IRFlare.LaunchFlare))]
    internal static class FlareBurnPatch
    {
        private static void Postfix(IRFlare __instance)
        {
            try
            {
                if (__instance == null) return;
                FlareSettings settings = FlareHeat.Settings;
                float bright = FlareRules.BurnScale(settings != null ? settings.FlareBrightness.Value : 1f);
                if (bright > 1f)
                {
                    // Each flare is a fresh object (the game destroys it at burnout), so scaling once here is safe.
                    float spread = Mathf.Sqrt(bright);
                    Light light = __instance.flareLight;
                    if (light != null)
                    {
                        light.intensity *= bright;
                        light.range *= spread;
                    }
                    ParticleSystem glowSystem = __instance.flareParticles;
                    if (glowSystem != null)
                    {
                        ParticleSystem.MainModule glowMain = glowSystem.main;
                        glowMain.startSizeMultiplier *= spread;
                    }
                }
                float gameBurn = __instance.burnTime;
                float scale = FlareRules.BurnScale(settings != null ? settings.FlareBurnScale.Value : 1f);
                if (scale > 1f)
                {
                    __instance.burnTime *= scale;
                    ParticleSystem glow = __instance.flareParticles;
                    if (glow != null)
                    {
                        ParticleSystem.MainModule main = glow.main;
                        if (!main.loop && main.duration < __instance.burnTime) main.loop = true;
                    }
                }
                FlareHeat.State state = FlareHeat.Register(__instance.IR, __instance.burnTime);
                if (state != null)
                {
#if PUBLIC_BUILD
                    state.GameBurn = gameBurn;
#endif
                    Light flareLight = __instance.flareLight;
                    if (flareLight != null)
                    {
                        state.BaseLight = flareLight.intensity;
                        state.HasLight = true;
                        state.GameColour = flareLight.color;
                        Color game = state.GameColour.linear;
                        state.Match = FlareRules.LightMatch(game.r, game.g, game.b);
                    }
                    ParticleSystem glowParticles = __instance.flareParticles;
                    if (glowParticles != null)
                    {
                        state.BaseSize = glowParticles.main.startSizeMultiplier;
                        state.HasGlow = true;
                        glowParticles.TryGetComponent(out state.Glow);
                    }
                }
            }
            catch (Exception e) { PatchGuard.Report("Flares.Burn", e); }
        }
    }

    // Cooling: the flare's heat fades from 1 at release to 0 at burnout (the game holds it at 1 throughout).
    // Its light and glow follow the same curve, with a flicker that grows as it gutters out.
    // The lamp's colour is set here too: this runs before a new flare is first drawn, and it follows the look being switched.
    [HarmonyPatch(typeof(IRFlare), "Update")]
    internal static class FlareCoolPatch
    {
        private static void Postfix(IRFlare __instance)
        {
            try
            {
                if (__instance == null || __instance.burnTime <= 0f) return;
                IRSource source = __instance.IR;
                if (!FlareHeat.TryGet(source, out FlareHeat.State state)) return;
                float heat = FlareHeat.HeatOf(state);
#if PUBLIC_BUILD
                FlareHeat.EndAsInGame(__instance, source, state);
#else
                if (FlareHeat.KeepUntilBurnout) source.intensity = heat;
#endif

                FlareSettings settings = FlareHeat.Settings;
                if (settings == null) return;
                bool fade = settings.Fades;
                float flickerStrength = settings.FlareFlicker.Value;
                bool simulated = state.Simulated;
                if (!fade && flickerStrength <= 0f && !simulated && !state.Tinted) return;

                float look = fade ? heat : 1f;
                float age = Time.timeSinceLevelLoad - state.Launched;
                float flicker = FlareRules.Flicker(Mathf.PerlinNoise(state.Seed, age * FlareRules.FlickerSpeed), heat, flickerStrength);

                if (state.HasLight && __instance.flareLight != null)
                {
                    Light lamp = __instance.flareLight;
                    lamp.intensity = state.BaseLight * look * flicker * (simulated ? state.Match : 1f);
                    if (simulated)
                    {
                        FlareRules.LightColour(look, out float r, out float g, out float b);
                        lamp.color = new Color(r, g, b).gamma;   // a lamp's colour is sRGB
                    }
                    else if (state.Tinted) lamp.color = state.GameColour;
                    state.Tinted = simulated;
                }
                if (state.HasGlow && __instance.flareParticles != null)
                {
                    ParticleSystem.MainModule glowMain = __instance.flareParticles.main;
                    // Size follows the square root so the glow shrinks gently rather than vanishing.
                    glowMain.startSizeMultiplier = state.BaseSize * Mathf.Sqrt(look) * Mathf.Lerp(1f, flicker, 0.5f);
                }
            }
            catch (Exception e) { PatchGuard.Report("Flares.Cool", e); }
        }
    }

#if !PUBLIC_BUILD
    // The game drops a flare from the aircraft's heat once it is 100 m away; keep it until it burns out
    // (the game's own burnout code then removes it).
    [HarmonyPatch(typeof(IRFlare), "CheckFlareDistance")]
    internal static class FlareKeepPatch
    {
        private static bool Prefix() => !FlareHeat.KeepUntilBurnout;
    }

    // The game picks the heat source a new IR missile locks at random, after pruning everything over 100 m
    // from the aircraft. Keep burning flares in the draw at any distance and weight them by their heat, so a
    // fresh flare is as likely to be picked as an engine (the game's own odds) and a cooling one less so.
    [HarmonyPatch(typeof(Unit), nameof(Unit.GetIRSource))]
    internal static class FlareHeatPickPatch
    {
        private static bool Prefix(Unit __instance, ref IRSource __result)
        {
            if (!FlareHeat.KeepUntilBurnout || __instance == null) return true;
            try
            {
                List<IRSource> sources = __instance.IRSources;
                if (sources == null) return true;
                GlobalPosition at = __instance.GlobalPosition();
                float total = 0f;
                for (int i = sources.Count - 1; i >= 0; i--)
                {
                    IRSource s = sources[i];
                    if (s == null || s.transform == null) { sources.RemoveAt(i); continue; }
                    if (FlareHeat.TryGet(s, out _))
                    {
                        if (s.intensity <= 0f) { sources.RemoveAt(i); continue; }
                        total += Mathf.Clamp01(s.intensity);
                        continue;
                    }
                    if (FastMath.OutOfRange(s.transform.GlobalPosition(), at, FlareRules.NativeKeepRange)) { sources.RemoveAt(i); continue; }
                    total += 1f;
                }
                __result = null;
                if (sources.Count == 0 || total <= 0f) return false;
                float pick = UnityEngine.Random.Range(0f, total);
                for (int i = 0; i < sources.Count; i++)
                {
                    IRSource s = sources[i];
                    pick -= FlareHeat.TryGet(s, out _) ? Mathf.Clamp01(s.intensity) : 1f;
                    if (pick <= 0f) { __result = s; return false; }
                }
                __result = sources[sources.Count - 1];
                return false;
            }
            catch (Exception e)
            {
                PatchGuard.Report("Flares.Pick", e);
                return true;
            }
        }
    }

    // Flares between the missile and the aircraft dazzle an IR seeker harder. The game adds
    // (1 + sideness) / flareRejectionCurrent of dazzle per flare; this adds the extra share first, so the
    // game's own check right after sees the boosted total.
    [HarmonyPatch(typeof(IRSeeker), "IRSeeker_OnTargetFlare")]
    internal static class FlareBetweenPatch
    {
        private static void Prefix(IRSeeker __instance, IRSource source)
        {
            try
            {
                FlareSettings settings = FlareHeat.Settings;
                float bonus = settings != null ? settings.FlareBetweenBonus.Value : 1f;
                if (bonus <= 1f || __instance == null || source == null || source.transform == null) return;
                Missile missile = __instance.missile;
                IRSource target = __instance.IRTarget;
                if (missile == null || missile.targetID.NotValid || target == null || target.transform == null) return;
                if (__instance.flareRejectionCurrent <= 0f) return;

                FlareHeat.Geometry(__instance.transform.position, target.transform.position, source.transform.position, out float sideness, out float between);
                __instance.dazzleAmount += FlareRules.ExtraDazzle(sideness, between, __instance.flareRejectionCurrent, bonus);
            }
            catch (Exception e) { PatchGuard.Report("Flares.Between", e); }
        }
    }

    // Lingering pull: while an IR missile still tracks the aircraft, every burning flare in the aircraft's heat
    // keeps adding a little dazzle at each lock check, scaled by its heat and by the between bonus. Once the
    // dazzle passes the game's own threshold the missile switches to the hottest flare, as it would on a release.
    [HarmonyPatch(typeof(IRSeeker), "IRLockCheck")]
    internal static class FlareLingerPatch
    {
        private static void Postfix(IRSeeker __instance, bool __result)
        {
            try
            {
                if (!__result || !FlareHeat.KeepUntilBurnout || __instance == null) return;
                FlareSettings settings = FlareHeat.Settings;
                float linger = settings != null ? settings.FlareLinger.Value : 0f;
                if (linger <= 0f || __instance.flareRejectionCurrent <= 0f) return;
                Missile missile = __instance.missile;
                IRSource target = __instance.IRTarget;
                Unit unit = __instance.targetUnit;
                if (missile == null || missile.disabled || missile.targetID.NotValid || unit == null) return;
                if (target == null || target.transform == null || target.flare) return;
                List<IRSource> sources = unit.IRSources;
                if (sources == null || sources.Count == 0) return;

                float bonus = settings.FlareBetweenBonus.Value;
                Vector3 seeker = __instance.transform.position, plane = target.transform.position;
                IRSource hottest = null;
                float hottestHeat = 0f, added = 0f;
                for (int i = 0; i < sources.Count; i++)
                {
                    IRSource s = sources[i];
                    if (s == null || s.transform == null || !s.flare || !FlareHeat.TryGet(s, out FlareHeat.State state)) continue;
                    float heat = Mathf.Clamp01(s.intensity);
                    if (heat <= 0f) continue;
                    FlareHeat.Geometry(seeker, plane, s.transform.position, out float sideness, out float between);
                    float release = FlareRules.ReleaseDazzle(sideness, between, __instance.flareRejectionCurrent, bonus);
                    added += FlareRules.LingerDazzle(release, heat, state.Total, linger);
                    if (heat > hottestHeat) { hottestHeat = heat; hottest = s; }
                }
                if (added <= 0f || hottest == null) return;
                __instance.dazzleAmount += added;

                // The game's own threshold, as in IRSeeker_OnTargetFlare.
                float distance = FastMath.Distance(seeker, plane);
                Vector3 toPlane = FastMath.NormalizedDirection(seeker, plane);
                float threshold = target.intensity * (1f + __instance.AspectCoef(toPlane)) /
                    (__instance.RangeCoef(distance) + Mathf.Clamp01(__instance.BackgroundBrightness(toPlane)) * 2f);
                if (__instance.dazzleAmount > threshold)
                {
                    __instance.LoseLock();
                    __instance.IRTarget = hottest;
                }
            }
            catch (Exception e) { PatchGuard.Report("Flares.Linger", e); }
        }
    }
#endif
}
