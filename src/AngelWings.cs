using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace BetterFlares
{
    internal enum AngelWingsMode { Off, Mercator, AllAircraft }

    // Angel wings, like an AC-130's salvo: one press of the countermeasure button pours out three dense streams, two to
    // the sides that droop into wings and one straight down as the tail. Your own aircraft in single player only: in
    // multiplayer every PC launches its own copy of the flares.
    [HarmonyPatch(typeof(FlareEjector), nameof(FlareEjector.Fire))]
    internal static class AngelWingsPatch
    {
        private const string Mercator = "CargoJet1";

        private static bool Applies(Aircraft aircraft)
        {
            AngelWingsMode mode = FlareHeat.Settings != null ? FlareHeat.Settings.AngelWings.Value : AngelWingsMode.Off;
            if (mode == AngelWingsMode.Off || aircraft == null || GameManager.gameState != GameState.SinglePlayer ||
                !GameManager.IsLocalAircraft(aircraft)) return false;
            return mode == AngelWingsMode.AllAircraft || (aircraft.definition != null && aircraft.definition.jsonKey == Mercator);
        }

        private static bool Prefix(FlareEjector __instance)
        {
            try
            {
                if (__instance == null) return true;
                AngelWingsProgram program = __instance.GetComponent<AngelWingsProgram>();
                if (!Applies(__instance.aircraft)) return program == null || !program.Running;   // a salvo under way finishes first
                if (program == null) program = __instance.gameObject.AddComponent<AngelWingsProgram>();
                program.Press(__instance);
                return false;
            }
            catch (Exception e)
            {
                PatchGuard.Report("Flares.AngelWings", e);
                return true;
            }
        }
    }

    // The extra flares that thicken the streams are for looks: they never join the aircraft's heat, so missiles only
    // react to the flares that cost ammunition.
    [HarmonyPatch(typeof(Unit), nameof(Unit.AddIRSource))]
    internal static class AngelWingsHeatPatch
    {
        private static bool Prefix() => !AngelWingsProgram.ForLooks;
    }

    internal sealed class AngelWingsProgram : MonoBehaviour
    {
        // Stream shapes, in degrees. Wings: up from the aircraft's wing line, and back. Tail: either side of straight down.
        private const float WingUp = 4f, WingSpread = 20f, WingBack = 5f, TailSpread = 7f;
        private const float SlowShare = 0.7f, FastShare = 1.15f;   // the mix of speeds that stretches each stream out
        private const float ThickSmokeSeconds = 2f;

        internal static bool ForLooks { get; private set; }

        private readonly Queue<(IRFlare Flare, float Until, float Rate)> thick = new Queue<(IRFlare, float, float)>();
        private FlareEjector ejector;
        private Transform tail;
        private int shot, shots, perStream;
        private float started, gap;

        internal bool Running => shot < shots;

        // Called every physics step while the button is held, so holding it keeps the salvo going.
        internal void Press(FlareEjector source)
        {
            if (Running || source.ammo <= 0 || source.aircraft.disabled) return;
            if (source.maxAmmo == -1) source.maxAmmo = source.ammo;   // as the game's own Fire does
            FlareSettings settings = FlareHeat.Settings;
            ejector = source;
            perStream = Mathf.Max(1, settings.AngelDensity.Value);
            shot = 0;
            shots = Mathf.Max(1, settings.AngelVolleys.Value) * perStream * 3;
            gap = settings.AngelInterval.Value / (perStream * 3);
            started = Time.timeSinceLevelLoad;
        }

        private void FixedUpdate()
        {
            float now = Time.timeSinceLevelLoad;
            while (thick.Count > 0 && thick.Peek().Until <= now)
            {
                (IRFlare flare, _, float rate) = thick.Dequeue();
                if (flare != null) flare.emitFrequency = rate;
            }
            if (!Running) return;
            try
            {
                Aircraft aircraft = ejector != null ? ejector.aircraft : null;
                if (aircraft == null || aircraft.disabled || !Sides(aircraft, out FlareEjector.EjectionPoint left, out FlareEjector.EjectionPoint right))
                {
                    shot = shots;
                    return;
                }
                int before = ejector.ammo;
                // One flare after another: left, right, tail, left, right, tail...
                while (Running && started + shot * gap <= now)
                {
                    int stream = shot % 3;
                    bool real = shot % (perStream * 3) < 2;   // in each volley, one to each side costs ammunition
                    if (real && ejector.ammo <= 0) { shot = shots; break; }
                    Launch(aircraft, stream == 0 ? left : right, left, right, stream, real);
                    shot++;
                }
                ejector.lastEjectionTime = now;
                ejector.enabled = true;   // runs the flare doors, on aircraft that have them
                if (ejector.ammo != before) aircraft.countermeasureManager.UpdateHUD();
            }
            catch (Exception e)
            {
                shot = shots;
                PatchGuard.Report("Flares.AngelWingsLaunch", e);
            }
        }

        // The innermost launcher on each side still attached; a lone one does both sides.
        private bool Sides(Aircraft aircraft, out FlareEjector.EjectionPoint left, out FlareEjector.EjectionPoint right)
        {
            left = right = null;
            float bestLeft = float.MaxValue, bestRight = float.MaxValue;
            foreach (FlareEjector.EjectionPoint p in ejector.ejectionPoints)
            {
                if (p == null || p.transform == null || p.part == null || p.part.IsDetached()) continue;
                float x = aircraft.transform.InverseTransformPoint(p.transform.position).x;
                if (x < 0f) { if (-x < bestLeft) { bestLeft = -x; left = p; } }
                else if (x < bestRight) { bestRight = x; right = p; }
            }
            left ??= right;
            right ??= left;
            return left != null;
        }

        private void Launch(Aircraft aircraft, FlareEjector.EjectionPoint point, FlareEjector.EjectionPoint left, FlareEjector.EjectionPoint right, int stream, bool real)
        {
            Transform frame = aircraft.transform;
            FlareSettings settings = FlareHeat.Settings;
            Vector3 direction;
            float speed;
            Transform from = point.transform;
            if (stream < 2)
            {
                float up = (WingUp + UnityEngine.Random.Range(-WingSpread, WingSpread)) * Mathf.Deg2Rad;
                float back = (WingBack + UnityEngine.Random.Range(-5f, 5f)) * Mathf.Deg2Rad;
                float side = stream == 0 ? -1f : 1f;
                direction = frame.right * (side * Mathf.Cos(up) * Mathf.Cos(back)) + frame.up * Mathf.Sin(up) - frame.forward * (Mathf.Cos(up) * Mathf.Sin(back));
                speed = settings.AngelSpeed.Value * FlareLoad.Force(aircraft);
            }
            else
            {
                if (tail == null) tail = new GameObject("BetterFlares tail launcher").transform;
                if (tail.parent != frame) tail.SetParent(frame, false);
                tail.position = (left.transform.position + right.transform.position) * 0.5f - frame.up;   // under the belly
                from = tail;
                direction = -frame.up + frame.right * Mathf.Tan(UnityEngine.Random.Range(-TailSpread, TailSpread) * Mathf.Deg2Rad)
                    + frame.forward * Mathf.Tan(UnityEngine.Random.Range(-5f, 5f) * Mathf.Deg2Rad);
                direction.Normalize();
                speed = settings.AngelTailSpeed.Value * FlareLoad.Force(aircraft);
            }
            speed *= UnityEngine.Random.Range(SlowShare, FastShare);
            Rigidbody body = point.part.rb != null ? point.part.rb : aircraft.rb;

            GameObject made = NetworkSceneSingleton<Spawner>.i.SpawnLocal(ejector.flarePrefab, Datum.origin);
            made.transform.position = from.position;
            IRFlare flare = made.GetComponent<IRFlare>();
            ForLooks = !real;
            try { flare.LaunchFlare(aircraft, from, body.linearVelocity + direction * speed); }
            finally { ForLooks = false; }

            float smoke = settings.SalvoSmoke;
            if (smoke > 1f && !FlareLook.Active)   // simulated smoke needs no extra puffs
            {
                thick.Enqueue((flare, Time.timeSinceLevelLoad + ThickSmokeSeconds, flare.emitFrequency));
                flare.emitFrequency *= smoke;
            }
            if (!real)
            {
                if (flare.flareLight != null) flare.flareLight.enabled = false;   // dozens of live lights would cost too much
                return;
            }
            ejector.ammo--;
            Sound(point);
        }

        // The game's own launch sound, set up the way it does.
        private void Sound(FlareEjector.EjectionPoint point)
        {
            if (point.sound == null)
            {
                AudioSource made = point.transform.gameObject.AddComponent<AudioSource>();
                made.outputAudioMixerGroup = SoundManager.i.EffectsMixer;
                made.clip = ejector.ejectionSound;
                made.volume = ejector.ejectionVolume;
                made.spatialBlend = 1f;
                made.dopplerLevel = 0f;
                made.spread = 5f;
                made.maxDistance = 40f;
                made.minDistance = 5f;
                point.sound = made;
            }
            point.sound.pitch = UnityEngine.Random.Range(0.8f, 1.2f);
            point.sound.PlayOneShot(ejector.ejectionSound);
        }

        private void OnDestroy()
        {
            if (tail != null) Destroy(tail.gameObject);
        }
    }
}
