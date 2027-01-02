using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace BetterFlares
{
    // Puts simulated flares and smoke in place of the game's sprites. The game's flare itself is not changed: it flies,
    // burns, lights, sounds and decoys as before, and only the two renderers of its sprites are switched off.
    // Its frame comes from FlareFramePatch, right after the camera has moved and may have shifted the world's origin.
    internal sealed class FlareLook : MonoBehaviour
    {
        private sealed class Flare
        {
            internal IRFlare Game;
            internal Transform From;
            internal Vector3 PlaneVel, Thrown, Gap;
            internal FlareHeat.State Heat;
            internal float Total, Age, Seed;
            internal int Id;
            internal bool Begun, BlackHawk;
        }

        // A plane whose wake stirs the smoke: one that launched simulated flares, or the player's own.
        private sealed class Plane
        {
            internal Aircraft Craft;
            internal int Key;
            internal float Until, Mass, NextMass, HeldAt = -1f;
            internal Vector3 Middle, HeldVel, Accel;   // Middle: of the wings, as the plane's own transform sees it
            internal bool Measured;
        }

        private const int MostPlanes = 8, MostBurning = 2000;   // RibbonLook has room for 2048
        private const float WakeSeconds = 15f, SlowestWake = 35f;

        private static FlareLook now;
        private readonly List<Flare> flares = new List<Flare>(256);
        private readonly List<Plane> planes = new List<Plane>(MostPlanes);
        private readonly List<Renderer> hidden = new List<Renderer>(512);
        private readonly List<int> drop = new List<int>();
        private readonly FlareBook book = new FlareBook();
        private readonly Vector3[] ways = { Vector3.up, Vector3.down };
        private readonly Color[] around = new Color[2];
        private FlareAssets assets;
        private IFlareLook look;
        private IFlareLookExtras extras;
        private Transform origin;
        private Aircraft own;
        private bool failed, wasOn, wakeFailed, clear = true;     // clear: no flare and no smoke in the air
        private float nextTidy, nextLog;
        private long spent;
        private int frames;

        // Whether a flare launched now gets the simulated look.
        internal static bool Active => now != null && now.look != null && !(now.look is NullLook) && FlareHeat.Settings.LookSimulated.Value;

        private void Awake()
        {
            now = this;
            try { assets = new FlareAssets(); assets.Load(); }
            catch (Exception e) { Fail(e); }
        }

        private void OnDestroy()
        {
            if (now == this) now = null;
            Stop();
            Shafts(false);
            Unload();
        }

        private void Unload()
        {
            try { look?.Dispose(); } catch (Exception e) { Plugin.Log.LogWarning("Flare look: " + e); }
            look = null;
            extras = null;
            assets?.Release();
            assets = null;
        }

        // From here on the game's own look, for the flares in the air too.
        private void Fail(Exception e)
        {
            failed = true;
            Plugin.Log.LogWarning("The simulated flares have stopped, the game's own look is back: " + e);
            Stop();
            Unload();
        }

        // Everything as the game has it, also for flares alive now and for puffs that outlive their flare.
        private void Stop()
        {
            foreach (Renderer r in hidden) if (r != null) r.enabled = true;
            hidden.Clear();
            flares.Clear();
            planes.Clear();
            own = null;
            book.Clear();
            try { look?.Clear(); } catch (Exception e) { Plugin.Log.LogWarning("Flare look: " + e); }
        }

        // The renderer goes, the system stays: the game tells burnout by its glow still playing, and other mods (X-40,
        // Eurofighter) add puffs of their own to the smoke system.
        private void Hide(ParticleSystem system)
        {
            if (system == null || !system.TryGetComponent(out ParticleSystemRenderer r) || !r.enabled) return;
            r.enabled = false;
            hidden.Add(r);
        }

        // Our Black Hawk (the MH-60L mod) drops a flare of its own, smaller and with a thinner trail. Known by the name the game keeps for its
        // kind of aircraft, whoever flies it; without that mod no aircraft has this name.
        private static readonly string[] BlackHawks = { "MH60L", "UH60L" };     // the second up to its 1.2.9

        private static bool IsBlackHawk(Aircraft aircraft) =>
            aircraft != null && aircraft.definition != null && Array.IndexOf(BlackHawks, aircraft.definition.jsonKey) >= 0;

        private static bool BlackHawkThere => Encyclopedia.Lookup != null && Array.Exists(BlackHawks, Encyclopedia.Lookup.ContainsKey);

        // Until it is there, or if it fails, that helicopter drops the usual flare.
        // Asked once as a mission loads, when all aircraft are known, and again only if one drops a flare without it: put in while the game runs.
        private bool smallFailed, askSmall;
        private Transform mission;

        private void Small()
        {
            if (Datum.origin != null && Datum.origin != mission)
            {
                mission = Datum.origin;
                askSmall = true;
            }
            if (!(look is TwoFlares two)) return;
            two.SmallWidth = FlareHeat.Settings.BlackHawkWidth;
            if (!askSmall) return;
            bool there = BlackHawkThere;
            FlareHeat.Settings.BlackHawk(there);
            askSmall = false;
            if (!there || two.HasSmall || smallFailed) return;
            try
            {
                assets.AddSmall(two);
                askSmall = assets.Unpacking;      // until that is done beside the game
                if (two.HasSmall) Plugin.Log.LogInfo("The Black Hawk's own flares are ready.");
            }
            catch (Exception e) { smallFailed = true; Plugin.Log.LogWarning("The Black Hawk drops the usual flares: " + e); }
        }

        internal static void Launched(IRFlare flare, Aircraft aircraft, Transform from)
        {
            FlareLook me = now;
            if (me == null || me.look == null || flare == null || !FlareHeat.Settings.LookSimulated.Value) return;
            if (me.flares.Count >= MostBurning) return;   // no room left at all: this one keeps the game's look
            Vector3 plane = aircraft != null && aircraft.rb != null ? aircraft.rb.linearVelocity : flare.velocity;
            FlareHeat.TryGet(flare.IR, out FlareHeat.State heat);
            me.flares.Add(new Flare
            {
                Game = flare, From = from, PlaneVel = plane, Thrown = flare.velocity - plane, Heat = heat,
                Total = flare.burnTime, Seed = UnityEngine.Random.value, BlackHawk = IsBlackHawk(aircraft)
            });
            me.Track(aircraft, Time.time + Mathf.Max(WakeSeconds, flare.burnTime + FlareHeat.Settings.LookSmokeSeconds.Value));
            if (me.look is TwoFlares two && !two.HasSmall && IsBlackHawk(aircraft)) me.askSmall = true;
            if (me.look is NullLook) return;
            me.Hide(flare.flareParticles);
            me.Hide(flare.smokeParticles);
        }

        internal static void Frame()
        {
            if (now != null && !now.failed) now.Run();
        }

        private void Run()
        {
            try
            {
                if (look == null)
                {
                    if (assets == null || !assets.Finish(out look)) return;
                    if (look == null) { failed = true; Unload(); Plugin.Log.LogInfo("No simulated flares in this build: the game's own look."); return; }
                    extras = look as IFlareLookExtras;
                    Plugin.Log.LogInfo("Simulated flares are ready.");
                }
                Small();
                Step();
            }
            catch (Exception e) { Fail(e); }
        }

        private void Step()
        {
            FlareSettings settings = FlareHeat.Settings;
            bool on = settings.LookSimulated.Value;
            LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
            // Switched off, or another mission: its map and its flares are gone.
            if (!on || level == null || Datum.origin == null || Datum.origin != origin)
            {
                if (wasOn || flares.Count > 0 && !on) Stop();
                wasOn = false;
                origin = Datum.origin;
                if (!on || level == null || origin == null) return;
            }
            if (flares.Count == 0 && book.Empty) { planes.Clear(); clear = true; return; }
            wasOn = true;
            if (clear) { clear = false; Shafts(true); }
            long t0 = Stopwatch.GetTimestamp();

            float dt = Time.deltaTime, clock = Time.time;   // both stand still while paused
            Vector3 wind = level.GetWind();
            for (int i = flares.Count - 1; i >= 0; i--)
            {
                if (Follow(flares[i], wind, dt, settings)) continue;
                if (flares[i].Begun) { look.End(flares[i].Id); book.Ended(flares[i].Id, clock); }
                flares[i] = flares[flares.Count - 1];
                flares.RemoveAt(flares.Count - 1);
            }

            float seconds = settings.LookSmokeSeconds.Value;
            // However many burn, some smoke outlives its flare: it must not vanish the moment one goes out.
            int most = settings.LookMost.Value;
            book.Tidy(clock, seconds, Mathf.Max(most, book.Burning + most / 3), drop);
            if (extras != null) foreach (int id in drop) extras.Drop(id);
            Wakes(wind, clock, settings.LookWake.Value);
            if (Time.unscaledTime > nextTidy)
            {
                nextTidy = Time.unscaledTime + 3f;
                hidden.RemoveAll(r => r == null);
            }

            CameraStateManager cameras = SceneSingleton<CameraStateManager>.i;
            Camera main = cameras != null ? cameras.mainCamera : null;
            if (main != null && !book.Empty)
            {
                extras?.Tune(settings.LookSmokeAmount.Value, seconds, settings.FlareBrightness.Value / 2f, level.useVolumetricClouds);
                Clouded(level, main, Time.unscaledTime);
                FlareLight light = Lit(level);
                RibbonLook.Ground = PhysicsLayers.StaticsMask;    // mountains and buildings shade the smoke
                look.Draw(main, Datum.originPosition, wind, in light, clock, dt);
            }
            spent += Stopwatch.GetTimestamp() - t0;
            frames++;
            if (settings.LookDebugLog.Value && Time.unscaledTime > nextLog)
            {
                nextLog = Time.unscaledTime + 10f;
                Plugin.Log.LogInfo($"Flares: {book.Burning} burning, {book.Smoking} smoking, {spent * 1000.0 / Stopwatch.Frequency / frames:0.000} ms of processor a frame. {look}");
                spent = 0;
                frames = 0;
            }
        }

        // False once it is out: burnt down, under water (the game ends it there) or gone. On the ground it burns on, standing still.
        private bool Follow(Flare f, Vector3 wind, float dt, FlareSettings settings)
        {
            IRFlare game = f.Game;
            if (game == null || game.burnTime <= 0f) return false;
            Vector3 pos = game.transform.GlobalPosition().AsVector3();
            if (!f.Begun)
            {
                // Now, not at the launch itself: that comes in a physics step, when the plane is not where it is drawn.
                if (f.From != null)
                {
                    f.Gap = f.From.GlobalPosition().AsVector3() - pos;
                    if (!FlareBook.Believable(f.Gap.magnitude, game.velocity.magnitude)) f.Gap = Vector3.zero;
                }
                f.Id = f.BlackHawk && look is TwoFlares two ? two.BeginSmall(pos + f.Gap, game.velocity, f.Total, f.Seed) : look.Begin(pos + f.Gap, game.velocity, f.Total, f.Seed);
                f.Begun = true;
                book.Began(f.Id);
                float pop = UnityEngine.Random.value < settings.LookPops.Value ? UnityEngine.Random.Range(0.35f, 1f) : 0f;
                extras?.Launch(f.Id, f.PlaneVel, f.Thrown, pop);
                return true;
            }
            f.Age += dt;
            if (f.Gap != Vector3.zero)
            {
                if (f.Age > 1f || game.velocity == Vector3.zero) f.Gap = Vector3.zero;
                else pos += f.Gap * FlareBook.Gap(f.Age);
            }
            look.Move(f.Id, pos, game.velocity - wind, Heat(f, settings), dt);
            return true;
        }

        // Remembers a plane until then. With no room left it takes the place of the one done soonest, if that is well before
        // it: planes launching at the same time must not push each other out in turn. The player's own always gets a place.
        private void Track(Aircraft craft, float until)
        {
            if (craft == null || craft.disabled) return;
            int soonest = -1;
            for (int i = 0; i < planes.Count; i++)
            {
                Plane p = planes[i];
                if (p.Craft == craft) { p.Until = Mathf.Max(p.Until, until); return; }
                if (p.Craft != own && (soonest < 0 || p.Until < planes[soonest].Until)) soonest = i;
            }
            if (planes.Count >= MostPlanes)
            {
                if (soonest < 0 || craft != own && planes[soonest].Until > until - 5f) return;
                planes.RemoveAt(soonest);
            }
            planes.Add(new Plane { Craft = craft, Key = craft.GetInstanceID(), Until = until });
        }

        // Tells the renderer where the wings are and how hard they push the air down. A fault here costs only the wakes.
        private void Wakes(Vector3 wind, float clock, float strength)
        {
            if (extras == null || wakeFailed || !(strength > 0f)) return;
            try
            {
                own = GameManager.GetLocalAircraft(out Aircraft mine) ? mine : null;
                Track(own, clock);
                for (int i = planes.Count - 1; i >= 0; i--)
                {
                    Plane p = planes[i];
                    if (p.Craft == null || p.Craft.disabled || p.Craft.definition == null || clock > p.Until) planes.RemoveAt(i);
                    else Wake(p, wind, clock, strength);
                }
            }
            catch (Exception e) { wakeFailed = true; planes.Clear(); Plugin.Log.LogWarning("The wakes of planes no longer stir the smoke: " + e); }
        }

        private void Wake(Plane p, Vector3 wind, float clock, float strength)
        {
            Aircraft craft = p.Craft;
            Rigidbody body = craft.CockpitRB();
            if (body == null) return;
            // The speed changes in physics steps, so its change is taken over several of them.
            Vector3 vel = body.linearVelocity;
            float since = clock - p.HeldAt;
            if (p.HeldAt < 0f || since > 1f) { p.HeldAt = clock; p.HeldVel = vel; p.Accel = Vector3.zero; }
            else if (since >= 0.08f)
            {
                p.Accel = Vector3.Lerp(p.Accel, Vector3.ClampMagnitude((vel - p.HeldVel) / since, 150f), 0.6f);
                p.HeldVel = vel;
                p.HeldAt = clock;
            }
            Vector3 air = vel - wind;
            float speed = air.magnitude;
            if (clock >= p.NextMass) { p.NextMass = clock + 2f; p.Mass = Mathf.Max(craft.GetMass(), 1000f); }
            if (Rotors(craft, p, air, strength) || speed < SlowestWake || craft.radarAlt < 1f) return;   // radarAlt: 0 on its wheels
            float span = Mathf.Clamp(craft.definition.width, 5f, 90f);
            if (!p.Measured)
            {
                p.Measured = true;
                p.Middle = Wings(craft);
                if (FlareHeat.Settings.LookDebugLog.Value)
                    Plugin.Log.LogInfo($"Wake of {craft.definition.jsonKey}: {p.Mass / 1000f:0.0} t, {span:0.0} m span, wings {p.Middle.y:0.0} m above and {p.Middle.z:0.0} m ahead of its own origin.");
            }
            Vector3 pos = craft.transform.TransformPoint(p.Middle).ToGlobalPosition().AsVector3();
            Vector3 ahead = air / speed, lift = p.Accel + Vector3.up * 9.81f;
            lift -= ahead * Vector3.Dot(lift, ahead);
            extras.Plane(p.Key, pos, air, lift, p.Mass, span, LevelInfo.GetAirDensity(pos.y), strength, jetAt, jetPush, Jets(craft, pos));
        }

        // Every engine's exhaust: where it leaves the plane, from the middle of the wings, and its thrust in N. Jet engines keep their nozzles
        // to themselves; should a game update rename those, the engine's own place does.
        private static readonly Vector3[] jetAt = new Vector3[12];
        private static readonly float[] jetPush = new float[12];
        private static readonly FieldInfo fanNozzles = AccessTools.Field(typeof(Turbofan), "nozzles"), jetNozzles = AccessTools.Field(typeof(Turbojet), "nozzles");

        private static int Jets(Aircraft craft, Vector3 middle)
        {
            int n = 0;
            foreach (IEngine e in craft.engines)
            {
                if (!(e is Component c) || c == null || e is RotorShaft) continue;
                float push = e.GetThrust();
                if (!(push > 0f)) continue;
                var nozzles = (e is Turbofan ? fanNozzles?.GetValue(e) : e is Turbojet ? jetNozzles?.GetValue(e) : null) as JetNozzle[];
                int several = nozzles == null ? 0 : nozzles.Length;
                for (int i = 0; i < Mathf.Max(several, 1) && n < jetAt.Length; i++)
                {
                    Transform at = several > 0 && nozzles[i] != null ? nozzles[i].transform : c.transform;
                    jetAt[n] = at.position.ToGlobalPosition().AsVector3() - middle;
                    jetPush[n++] = push / Mathf.Max(several, 1);
                }
            }
            return n;
        }

        // Rotors blow the air down as they turn. The game lists them among the engines, and keeps the length of their blades to itself.
        // Flown fast, all of them together leave a wake like a wing's. False when none turns.
        private static readonly FieldInfo bladeLength = AccessTools.Field(typeof(RotorShaft), "bladeLength");

        private bool Rotors(Aircraft craft, Plane p, Vector3 air, float strength)
        {
            float most = 0f, area = 0f;
            foreach (IEngine e in craft.engines)
                if (Turns(e, out RotorShaft r, out float blade)) { most = Mathf.Max(most, blade); area += blade * blade; }
            if (most <= 0f) return false;

            Vector3 middle = Vector3.zero, up = Vector3.zero, right = craft.transform.right;
            float half = 0f, lift = 0f, density = LevelInfo.GetAirDensity(craft.transform.position.GlobalY());
            Vector3 body = craft.transform.position.ToGlobalPosition().AsVector3();
            foreach (IEngine e in craft.engines)
            {
                if (!Turns(e, out RotorShaft r, out float blade)) continue;
                Transform hub = r.transform;
                Vector3 pos = hub.position.ToGlobalPosition().AsVector3();
                // One flown by somebody else's computer may not know its thrust: then the rotors carry the weight between them.
                float push = r.GetThrust(), share = blade * blade / area, weight = p.Mass * 9.81f * share;
                if (craft.radarAlt > 3f && push < 0.2f * weight && blade > 0.4f * most) push = weight;
                if (!(push > 0f)) continue;
                extras.Rotor(pos, hub.up, blade, push, air, density, body.y - craft.radarAlt, strength);
                if (blade < 0.4f * most) continue;   // a tail rotor
                middle += (pos - body) * push;
                up += hub.up * push;
                lift += push;
                float flat = Vector3.Dot(hub.up, right);
                half = Mathf.Max(half, Mathf.Abs(Vector3.Dot(pos - body, right)) + blade * Mathf.Sqrt(Mathf.Max(1f - flat * flat, 0f)));
            }
            float speed = air.magnitude, wing = 1f - FlareRotor.Hovers(speed);
            if (lift <= 0f || wing <= 0f || craft.radarAlt < 1f) return true;
            // Only what holds it up: the rest of the thrust drives it on.
            Vector3 ahead = air / speed;
            up /= p.Mass;
            up -= ahead * Vector3.Dot(up, ahead);
            extras.Plane(p.Key, body + middle / lift, air, up, p.Mass, Mathf.Clamp(half * 2f, 5f, 90f), density, strength, jetAt, jetPush, 0, wing);
            return true;
        }

        private static bool Turns(IEngine e, out RotorShaft r, out float blade)
        {
            r = e as RotorShaft;
            blade = 0f;
            if (r == null || !(r.GetRPMRatio() > 0.3f)) return false;
            blade = bladeLength?.GetValue(r) is float b ? b : 6f;
            return blade > 0.5f;
        }

        // The middle of the wings, from the game's own lifting parts: by area, by how flat they lie (not the fins) and by how
        // far out they reach (hardly the tailplanes or the body). From the plane's list of parts, not from its children: close
        // to the camera the game flies each part as a body of its own, outside the plane.
        private static Vector3 Wings(Aircraft craft)
        {
            Transform frame = craft.transform;
            Vector3 sum = Vector3.zero;
            float total = 0f;
            foreach (AeroPart part in craft.partsWithAero)
            {
                if (part == null || part.IsDetached() || part.LiftNormal == null || !(part.WingArea > 0f)) continue;
                Vector3 at = frame.InverseTransformPoint(part.LiftNormal.position + part.LiftNormal.rotation * part.CenterOfLift);
                float weight = part.WingArea * Mathf.Abs(Vector3.Dot(part.LiftNormal.up, frame.up)) * Mathf.Abs(at.x);
                sum += at * weight;
                total += weight;
            }
            if (total <= 0f) return Vector3.zero;
            sum /= total;
            return new Vector3(0f, sum.y, sum.z);
        }

        // As bright as Better Flares makes the flare's lamp, flicker and all, within 0 to 1.
        private static float Heat(Flare f, FlareSettings settings)
        {
            float elapsed = f.Total - f.Game.burnTime;
            float heat = FlareRules.Heat(elapsed, f.Total);
            float noise = Mathf.PerlinNoise(f.Heat != null ? f.Heat.Seed : f.Seed * 1000f, elapsed * FlareRules.FlickerSpeed);
            return FlareRules.Shown(settings.Fades ? heat : 1f, noise, heat, settings.FlareFlicker.Value);
        }

        // The shadows of the clouds, as the game lays them over the world.
        private readonly CloudShade shade = new CloudShade();
        private Light shadeLamp;
        private UniversalAdditionalLightData shadeData;

        private void Clouded(LevelInfo level, Camera main, float time)
        {
            RibbonLook.Clouds = shade;
            Light lamp = level.useVolumetricClouds ? level.GetActiveDirectLight() : null;
            if (lamp != shadeLamp) { shadeLamp = lamp; shadeData = lamp != null ? lamp.GetComponent<UniversalAdditionalLightData>() : null; shade.Forget(); }
            RenderTexture map = shadeData != null ? lamp.cookie as RenderTexture : null;
            float floor = Datum.originPosition.y + level.cloudHeight - 250f;
            shade.Update(map, lamp != null ? lamp.transform : null, shadeData != null ? shadeData.lightCookieOffset : default, shadeData != null ? shadeData.lightCookieSize : default,
                Datum.originPosition, main.transform.position, floor, map != null ? floor + level.GetVolumetricCloudWeather().thickness : floor, time);
        }

        // The light the game's own lit smoke gets (as in the Smoke Wake mod): its main light, dimmed under storm cloud, and
        // the sky's. Asked of the game, not of the shaders: theirs belongs to whichever camera drew last.
        private FlareLight Lit(LevelInfo level)
        {
            Light lamp = level.GetActiveDirectLight();
            Vector3 to = Vector3.up;
            Color sun = Color.black;
            if (lamp != null && lamp.isActiveAndEnabled)
            {
                to = -lamp.transform.forward;
                sun = lamp.color.linear * lamp.intensity;
                if (lamp.useColorTemperature && GraphicsSettings.lightsUseColorTemperature) sun *= Mathf.CorrelatedColorTemperatureToRGB(lamp.colorTemperature);
            }
            float gets = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.02f, 0.08f, to.y));
            // Without the map of cloud shadows, by the one figure for the whole sky.
            if (level.useVolumetricClouds && !shade.On) gets *= 1f - Mathf.InverseLerp(0.7f, 1f, level.GetVolumetricCloudWeather().baseCoverage);
            RenderSettings.ambientProbe.Evaluate(ways, around);
            Color sky = around[0], ground = around[1];
            if (sky.maxColorComponent < 1e-4f) { sky = RenderSettings.ambientSkyColor.linear; ground = RenderSettings.ambientGroundColor.linear; }
            // The game's fog is plain exponential; the squared kind is matched at 3 km.
            float haze = !RenderSettings.fog ? 0f : RenderSettings.fogDensity;
            if (RenderSettings.fogMode == FogMode.ExponentialSquared) haze *= haze * 3000f;
            return new FlareLight { ToSun = to, Sun = sun * gets, Sky = sky, Ground = ground, Haze = RenderSettings.fogColor.linear, HazeDensity = haze };
        }

        // Canopy Rain draws its far shafts of rain over all smoke, which has no depth. Drawn right after the game's clouds
        // they stay behind it. Smoke Wake does the same, to the same value. Done once as the first flare
        // comes into a clear sky, as either may have been reloaded since.
        private UnityEngine.Object rain;
        private FieldInfo rainShafts;
        private bool rainFailed;
        private static readonly string[] RainMods = { "local.betterweather", "local.canopyrain" };

        // Straight from the mod that draws the rain to its host object, which carries the rain.
        private void FindRain()
        {
            foreach (string guid in RainMods)
            {
                BaseUnityPlugin plugin = OtherMods.Get(guid);
                if (plugin == null) continue;
                Type t = plugin.GetType().Assembly.GetType("CanopyRain.RainController");
                FieldInfo shafts = t == null ? null : AccessTools.Field(t, "shafts"), host = AccessTools.Field(plugin.GetType(), "host");
                if (shafts == null || host == null || !(host.GetValue(plugin) is GameObject on) || on == null) continue;
                rain = on.GetComponent(t);
                rainShafts = shafts;
                if (rain != null) return;
            }
        }

        private void Shafts(bool behind)
        {
            if (rainFailed) return;
            try
            {
                if (rain == null && behind) FindRain();
                if (rain == null || !(rainShafts.GetValue(rain) is ScriptableRenderPass pass)) return;
                RenderPassEvent want = behind ? RenderPassEvent.BeforeRenderingTransparents + 2 : RenderPassEvent.AfterRenderingTransparents;
                if (pass.renderPassEvent != want) pass.renderPassEvent = want;
            }
            catch (Exception e) { rainFailed = true; Plugin.Log.LogWarning("Rain shafts: " + e.Message); }
        }
    }

    // Once a frame, after CameraStateManager has moved the camera and shifted the origin: earlier, the smoke would jump by
    // the shift for one frame. Tied to that method because a script order may not hold for a DLL loaded while the game runs.
    [HarmonyPatch(typeof(CameraStateManager), "LateUpdate")]
    internal static class FlareFramePatch
    {
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        private static void Postfix() => FlareLook.Frame();
    }

    // Last of all that happens at a launch, so that the burn time and heat are the final ones. Coloured show flares are
    // another class (SpecialFlare) and keep their look.
    [HarmonyPatch(typeof(IRFlare), nameof(IRFlare.LaunchFlare))]
    internal static class FlareLookPatch
    {
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        private static void Postfix(IRFlare __instance, Aircraft aircraft, Transform launchPoint)
        {
            try { FlareLook.Launched(__instance, aircraft, launchPoint); }
            catch (Exception e) { PatchGuard.Report("Flares.Look", e); }
        }
    }
}
