using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace BetterFlares
{
    // How many flares aircraft carry and how hard they are thrown, for all of them and for each one by itself. Single player only: in
    // multiplayer every PC counts and launches its own copy of the flares, so other numbers on one of them would no longer agree.
    internal static class FlareLoad
    {
        internal const float MostAmount = 5f, MostForce = 4f, Follow = -1f;

        // What an ejector had from the game or its mod, and what we made of it. When it no longer holds what we made, somebody else has
        // changed it since, and that is what counts from then on.
        private sealed class Known { internal bool Counted, Thrown; internal int Count, SetCount; internal float Speed, SetSpeed; }
        private static ConditionalWeakTable<FlareEjector, Known> known = new ConditionalWeakTable<FlareEjector, Known>();

        internal static bool On => FlareHeat.Settings != null && GameManager.gameState == GameState.SinglePlayer;

        // In whole salvos, as the game's own counts are: with one flare left for a salvo of two it would throw both and count down to -1.
        internal static int Scaled(int count, float scale, int salvo)
        {
            if (count <= 0 || scale == 1f) return count;
            if (scale <= 0f) return 0;
            if (salvo < 1 || count % salvo != 0) salvo = 1;
            return Mathf.Max(1, Mathf.RoundToInt(count * scale / salvo)) * salvo;
        }

        private static string Key(Aircraft aircraft) => aircraft != null && aircraft.definition != null ? aircraft.definition.jsonKey : null;

        // Before the game counts the flares of a new aircraft.
        internal static void Fill(FlareEjector e, Aircraft aircraft)
        {
            if (!On || aircraft == null) return;
            Known k = known.GetOrCreateValue(e);
            if (k.Counted) return;                 // attached first and woken later
            k.Counted = true;
            k.Count = e.ammo;
            k.SetCount = e.ammo = e.maxAmmo = Scaled(e.ammo, FlareHeat.Settings.Amount.For(Key(aircraft)), e.ejectionGrouping);
        }

        // Before a rearm: what full means now.
        internal static void Refill(FlareEjector e)
        {
            if (!known.TryGetValue(e, out Known k)) { if (!On) return; k = known.GetOrCreateValue(e); }
            if (!k.Counted || e.maxAmmo != k.SetCount) k.Count = e.maxAmmo;
            k.Counted = true;
            k.SetCount = e.maxAmmo = On ? Scaled(k.Count, FlareHeat.Settings.Amount.For(Key(e.aircraft)), e.ejectionGrouping) : k.Count;
        }

        internal static void Throw(FlareEjector e)
        {
            if (!known.TryGetValue(e, out Known k)) { if (!On) return; k = known.GetOrCreateValue(e); }
            if (!k.Thrown || e.ejectionVelocity != k.SetSpeed) k.Speed = e.ejectionVelocity;
            k.Thrown = true;
            k.SetSpeed = e.ejectionVelocity = On ? k.Speed * Force(e.aircraft) : k.Speed;
        }

        internal static float Force(Aircraft aircraft) => On ? FlareHeat.Settings.Force.For(Key(aircraft)) : 1f;

        // The mod is taken out while the game runs: the flares left aboard stay, the rest is the game's own again.
        internal static void Restore()
        {
            foreach (FlareEjector e in Resources.FindObjectsOfTypeAll<FlareEjector>())
            {
                if (e == null || !known.TryGetValue(e, out Known k)) continue;
                if (k.Counted && e.maxAmmo == k.SetCount) e.maxAmmo = k.Count;
                if (k.Thrown && e.ejectionVelocity == k.SetSpeed) e.ejectionVelocity = k.Speed;
            }
            known = new ConditionalWeakTable<FlareEjector, Known>();
        }
    }

    [HarmonyPatch(typeof(FlareEjector), "Awake")]
    internal static class FlareFillPatch
    {
        private static void Prefix(FlareEjector __instance)
        {
            try { FlareLoad.Fill(__instance, __instance.aircraft); }
            catch (Exception e) { PatchGuard.Report("Flares.Fill", e); }
        }
    }

    // Flares that come with something hung on the aircraft only learn here whose they are.
    [HarmonyPatch(typeof(Countermeasure), nameof(Countermeasure.AttachToUnit))]
    internal static class FlareAttachPatch
    {
        private static void Prefix(Countermeasure __instance, Aircraft aircraft)
        {
            try { if (__instance is FlareEjector e && e.aircraft == null) FlareLoad.Fill(e, aircraft); }
            catch (Exception e) { PatchGuard.Report("Flares.Attach", e); }
        }
    }

    [HarmonyPatch(typeof(FlareEjector), nameof(FlareEjector.Rearm))]
    internal static class FlareRefillPatch
    {
        private static void Prefix(FlareEjector __instance)
        {
            try { FlareLoad.Refill(__instance); }
            catch (Exception e) { PatchGuard.Report("Flares.Refill", e); }
        }
    }

    [HarmonyPatch(typeof(FlareEjector), nameof(FlareEjector.Fire))]
    internal static class FlareThrowPatch
    {
        private static void Prefix(FlareEjector __instance)
        {
            try { FlareLoad.Throw(__instance); }
            catch (Exception e) { PatchGuard.Report("Flares.Throw", e); }
        }
    }

    // One slider for all aircraft, and a list that folds out under it with one for each. An aircraft follows the main slider until its own is moved.
    internal sealed class PerAircraft
    {
        private readonly ConfigFile config;
        private readonly string section, what;
        private readonly float most;
        private readonly Func<AircraftList.Craft, float, string> tell;
        private readonly Dictionary<string, ConfigEntry<float>> own = new Dictionary<string, ConfigEntry<float>>(StringComparer.Ordinal);
        private bool open, drawnOpen, grown;
        private List<AircraftList.Craft> rows = AircraftList.All;

        internal ConfigEntry<float> Main { get; }

        internal PerAircraft(ConfigFile config, ConfigEntry<float> main, string section, string what, float most, Func<AircraftList.Craft, float, string> tell)
        {
            this.config = config; Main = main; this.section = section; this.what = what; this.most = most; this.tell = tell;
        }

        internal float For(string key)
        {
            float v = string.IsNullOrWhiteSpace(key) ? FlareLoad.Follow : Own(key).Value;
            return v < 0f ? Main.Value : v;
        }

        // The settings file does not take these in a name.
        internal static string Clean(string key)
        {
            var c = key.Trim().ToCharArray();
            for (int i = 0; i < c.Length; i++) if (c[i] < ' ' || "=\\\"'[]".IndexOf(c[i]) >= 0 || (i == 0 && c[i] == '#')) c[i] = '_';
            return c.Length == 0 ? "_" : new string(c);
        }

        private ConfigEntry<float> Own(string key)
        {
            if (own.TryGetValue(key, out ConfigEntry<float> e)) return e;
            e = own[key] = Made(key);
            if (key == "MH60L")      // the Black Hawk's name since its 1.3.0: what was chosen for it under the old one moves over
            {
                ConfigEntry<float> old = Made("UH60L");
                if (e.Value < 0f && old.Value >= 0f) e.Value = old.Value;
                config.Remove(old.Definition);
                if (config.SaveOnConfigSet) config.Save();
            }
            return e;
        }

        private ConfigEntry<float> Made(string key)
        {
            return config.Bind(section, Clean(key), FlareLoad.Follow, new ConfigDescription(what + " of this aircraft. -1 follows the main slider.",
                new AcceptableValueRange<float>(FlareLoad.Follow, most), new ConfigurationManagerAttributes { Browsable = false }));
        }

        // All at once, so that the file is written once and not for every aircraft.
        private void Know(List<AircraftList.Craft> all)
        {
            bool save = config.SaveOnConfigSet, added = false;
            config.SaveOnConfigSet = false;
            try { foreach (AircraftList.Craft c in all) if (!own.ContainsKey(c.Key)) { Own(c.Key); added = true; } }
            finally { config.SaveOnConfigSet = save; }
            if (added && save) config.Save();
        }

        // Drawn by the settings window (F1) in place of a setting.
        internal void Draw(ConfigEntryBase _)
        {
            if (Event.current.type == EventType.Layout) { drawnOpen = open; if (open || rows.Count == 0) { AircraftList.Look(); grown |= open && rows.Count != AircraftList.All.Count; rows = AircraftList.All; Know(rows); } }
            else if (grown && Event.current.type == EventType.Repaint) { grown = false; SettingsHeight.Remeasure(); }
            GUILayout.BeginVertical();
            try
            {
                int changed = 0;
                foreach (AircraftList.Craft c in rows) if (own.TryGetValue(c.Key, out ConfigEntry<float> o) && o.Value >= 0f) changed++;
                string title = (drawnOpen ? "\u25BC " : "\u25BA ") + what + " of each aircraft" + (changed > 0 ? "  (" + changed + " set)" : "");
                if (GUILayout.Button(new GUIContent(title, "An aircraft follows the slider above until you move its own. Aircraft from other mods are listed too."), GUILayout.ExpandWidth(true)))
                {
                    open = !open;
                    SettingsHeight.Remeasure();
                }
                if (drawnOpen) Rows();
            }
            finally { GUILayout.EndVertical(); }
        }

        private void Rows()
        {
            if (rows.Count == 0) { GUILayout.Label("The aircraft show up here once the game has loaded them."); return; }
            Color was = GUI.color;
            foreach (AircraftList.Craft c in rows)
            {
                ConfigEntry<float> e = Own(c.Key);
                bool set = e.Value >= 0f;
                float now = set ? e.Value : Main.Value;
                GUILayout.BeginHorizontal();
                if (!set) GUI.color = new Color(was.r, was.g, was.b, was.a * 0.7f);
                GUILayout.Label(new GUIContent(c.Name, c.Key), GUILayout.Width(205f));
                float moved = GUILayout.HorizontalSlider(now, 0f, most, GUILayout.ExpandWidth(true));
                GUILayout.Label("x" + now.ToString("0.00") + "  " + tell(c, now), GUILayout.Width(130f));
                GUI.color = was;
                bool enabled = GUI.enabled;
                GUI.enabled = enabled && set;
                bool reset = GUILayout.Button("Reset", GUILayout.ExpandWidth(false));
                GUI.enabled = enabled;
                GUILayout.EndHorizontal();
                if (reset) e.Value = FlareLoad.Follow;
                else if (Mathf.Abs(moved - now) > 0.001f) e.Value = Mathf.Round(moved * 20f) / 20f;
            }
            GUILayout.Space(8f);
        }
    }

    // Every aircraft with flares the game knows, those of other mods included: they are in the same list.
    internal static class AircraftList
    {
        internal sealed class Craft { internal string Key, Name; internal int[] Flares, Salvos; internal float Speed; }

        internal static List<Craft> All { get; private set; } = new List<Craft>();
        private static readonly HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        private static float next;

        internal static void Look()
        {
            if (Time.unscaledTime < next && All.Count > 0) return;
            next = Time.unscaledTime + 2f;
            seen.Clear();
            var found = new List<Craft>();
            if (Encyclopedia.Lookup == null || Encyclopedia.Lookup.Count == 0) return;      // not loaded yet: asking for it now logs an error
            if (Encyclopedia.i != null && Encyclopedia.i.aircraft != null) foreach (AircraftDefinition d in Encyclopedia.i.aircraft) Add(found, d);
            foreach (UnitDefinition u in Encyclopedia.Lookup.Values) Add(found, u as AircraftDefinition);
            found.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            All = found;      // a new one: a list being drawn keeps the old one until its next layout
        }

        private static void Add(List<Craft> to, AircraftDefinition d)
        {
            if (d == null || d.unitPrefab == null || string.IsNullOrWhiteSpace(d.jsonKey) || !d.IsAllowed(true) || !seen.Add(d.jsonKey)) return;
            FlareEjector[] ejectors = d.unitPrefab.GetComponentsInChildren<FlareEjector>(true);
            if (ejectors.Length == 0) return;
            var c = new Craft { Key = d.jsonKey, Name = string.IsNullOrEmpty(d.unitName) ? d.jsonKey : d.unitName, Flares = new int[ejectors.Length], Salvos = new int[ejectors.Length] };
            for (int i = 0; i < ejectors.Length; i++) { c.Flares[i] = ejectors[i].ammo; c.Salvos[i] = ejectors[i].ejectionGrouping; c.Speed = Mathf.Max(c.Speed, ejectors[i].ejectionVelocity); }
            to.Add(c);
        }

        internal static string Flares(Craft c, float scale)
        {
            int n = 0;
            for (int i = 0; i < c.Flares.Length; i++) n += FlareLoad.Scaled(c.Flares[i], scale, c.Salvos[i]);
            return n == 1 ? "1 flare" : n + " flares";
        }

        internal static string Speed(Craft c, float scale) => (c.Speed * scale).ToString("0") + " m/s";
    }

    // The settings window remembers how tall each mod's part was when first drawn, and leaves it out once that much has scrolled by. After
    // our list folds in or out it has to measure again.
    internal static class SettingsHeight
    {
        internal static void Remeasure()
        {
            try
            {
                if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("com.bepis.bepinex.configurationmanager", out BepInEx.PluginInfo window) || window.Instance == null) return;
                window.Instance.GetType().GetMethod("BuildSettingList", Type.EmptyTypes)?.Invoke(window.Instance, null);
            }
            catch (Exception e) { PatchGuard.Report("Settings.Height", e); }
        }
    }
}
