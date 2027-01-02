using BepInEx.Configuration;

namespace BetterFlares
{
    internal sealed class FlareSettings
    {
        public PerAircraft Amount { get; }
        public PerAircraft Force { get; }
        public ConfigEntry<float> FlareBurnScale { get; }
        public ConfigEntry<float> FlareBrightness { get; }
        public ConfigEntry<float> FlareFlicker { get; }
#if !PUBLIC_BUILD
        public ConfigEntry<bool> FlareVisualFade { get; }
        public ConfigEntry<float> FlareBetweenBonus { get; }
        public ConfigEntry<bool> FlareHeatUntilBurnout { get; }
        public ConfigEntry<float> FlareLinger { get; }
        public ConfigEntry<float> AngelSmoke { get; }
#endif
        public ConfigEntry<AngelWingsMode> AngelWings { get; }
        public ConfigEntry<float> AngelSpeed { get; }
        public ConfigEntry<int> AngelVolleys { get; }
        public ConfigEntry<float> AngelInterval { get; }
        public ConfigEntry<int> AngelDensity { get; }
        public ConfigEntry<float> AngelTailSpeed { get; }

        public ConfigEntry<bool> LookSimulated { get; }
        public ConfigEntry<float> LookSmokeAmount { get; }
        public ConfigEntry<float> LookSmokeSeconds { get; }
        public ConfigEntry<int> LookMost { get; }
        public ConfigEntry<float> LookWake { get; }
        public ConfigEntry<float> LookPops { get; }
        public ConfigEntry<bool> LookDebugLog { get; }

        // Not worth a setting in the version given away.
#if PUBLIC_BUILD
        public bool Fades => true;
        public float SalvoSmoke => 3f;
#else
        public bool Fades => FlareVisualFade.Value;
        public float SalvoSmoke => AngelSmoke.Value;
#endif

        // Only for the Black Hawk mod's own flares: made once that helicopter is in the game, so that nobody without it has it in the settings
        // window or the file. Should the helicopter go away again, the window hides it and the file keeps what was chosen.
        private readonly ConfigFile file;
        private readonly int blackHawkOrder;
        private ConfigEntry<float> blackHawk;
        private ConfigurationManagerAttributes blackHawkRow;
        public float BlackHawkWidth => blackHawk != null ? blackHawk.Value : 1f;

        internal void BlackHawk(bool there)
        {
            if (there && blackHawk == null)
            {
#if PUBLIC_BUILD
                const string section = "Advanced", name = "Black Hawk smoke width";
                blackHawkRow = new ConfigurationManagerAttributes { Order = blackHawkOrder, IsAdvanced = true };
#else
                const string section = "Look", name = "BlackHawkSmokeWidth";
                blackHawkRow = new ConfigurationManagerAttributes();
#endif
                blackHawk = file.Bind(section, name, 1f, new ConfigDescription("How wide the smoke trails of the MH-60L Black Hawk's own flares are. 1 is after real ones.",
                    new AcceptableValueRange<float>(0.5f, 2f), blackHawkRow));
            }
            if (blackHawkRow != null) blackHawkRow.Browsable = there;
        }

#if PUBLIC_BUILD
        // Few and plainly named. The fine tuning only shows in the settings window with "Advanced settings" ticked.
        public FlareSettings(ConfigFile config)
        {
            int order = 100;
            ConfigEntry<T> Add<T>(string section, string name, T value, string text, AcceptableValueBase range = null, bool advanced = false) =>
                config.Bind(section, name, value, new ConfigDescription(text, range, new ConfigurationManagerAttributes { Order = order--, IsAdvanced = advanced }));

            Amount = PerCraft(config, "Flares", true, () => order--);
            Force = PerCraft(config, "Flares", false, () => order--);
            FlareBrightness = Add("Flares", "Brightness", 2f, "How bright flares are. 1 is the game's own.", new AcceptableValueRange<float>(1f, 4f));
            FlareBurnScale = Add("Flares", "Burn time", 2f, "How long flares burn. 1 is the game's own, 2 is twice as long. Looks only: to missiles a flare still ends when it does in the base game.",
                new AcceptableValueRange<float>(1f, 4f));
            FlareFlicker = Add("Flares", "Flicker", 1f, "How much the light of a flare flickers. 0 is off.", new AcceptableValueRange<float>(0f, 2f));
            LookPops = Add("Flares", "Spark pops", 0.15f, "How many flares launch with a quick pop of sparks.", new AcceptableValueRange<float>(0f, 1f));

            LookSmokeAmount = Add("Smoke", "Thickness", 1f, "How thick the smoke is. 0 is no smoke.", new AcceptableValueRange<float>(0f, 2f));
            LookSmokeSeconds = Add("Smoke", "Duration", 20f, "Seconds until the smoke has faded away. Lower it if many flares cost too much frame rate.", new AcceptableValueRange<float>(5f, 60f));
            LookWake = Add("Smoke", "Aircraft wake", 2f, "How strongly planes and helicopters stir the smoke. 1 is true to life, 0 is off.", new AcceptableValueRange<float>(0f, 3f));

            AngelWings = Add("Angel wings", "Used by", AngelWingsMode.Mercator,
                "One press of the countermeasure button pours out an AC-130 style salvo. Single player only, and only for your own aircraft. Off: the game's own pattern.");
            AngelVolleys = Add("Angel wings", "Salvo length", 12, "How long one salvo is. Each step uses 2 flares of your ammunition.", new AcceptableValueRange<int>(1, 60));

            LookSimulated = Add("Advanced", "Simulated look", true, "Off: the game's own flare and smoke sprites, from the next flares on.", null, true);
            LookMost = Add("Advanced", "Most trails", 400, "How many flares and smoke trails are drawn at once. Beyond that the oldest smoke goes first. Burning flares are always drawn.",
                new AcceptableValueRange<int>(50, 600), true);
            AngelDensity = Add("Advanced", "Angel wings density", 2, "Flares per stream in each step of a salvo. The ones beyond your ammunition are for looks and decoy nothing. Lower it if a salvo costs too much frame rate.",
                new AcceptableValueRange<int>(1, 5), true);
            AngelInterval = Add("Advanced", "Angel wings interval", 0.1f, "Seconds between the steps of a salvo.", new AcceptableValueRange<float>(0.04f, 1f), true);
            AngelSpeed = Add("Advanced", "Angel wings side speed", 70f, "How fast the side streams leave the aircraft, in m/s. Higher makes wider, flatter wings.", new AcceptableValueRange<float>(20f, 120f), true);
            AngelTailSpeed = Add("Advanced", "Angel wings tail speed", 60f, "How fast the tail stream leaves the aircraft, in m/s. Higher makes a longer tail.", new AcceptableValueRange<float>(5f, 120f), true);
            blackHawkOrder = order--;
            file = config;
            LookDebugLog = Add("Advanced", "Debug log", false, "Log how many flares and trails there are and what they cost, every ten seconds.", null, true);
        }
#else
        public FlareSettings(ConfigFile config)
        {
            int order = 100;
            Amount = PerCraft(config, "Flare load", true, () => order--);
            Force = PerCraft(config, "Flare load", false, () => order--);
            FlareBurnScale = config.Bind("Flares", "BurnTimeScale", 2f,
                new ConfigDescription("How much longer IR flares burn than in the base game (light, glow and smoke trail). 1 is the game's own; 2 (default) burns twice as long. " +
                    "With HeatUntilBurnout on, the longer burn also keeps the flare in your aircraft's heat for longer.",
                    new AcceptableValueRange<float>(1f, 4f)));
            FlareBrightness = config.Bind("Flares", "Brightness", 2f,
                new ConfigDescription("How much brighter IR flares look than in the base game: the flare's light is this many times stronger and reaches further, " +
                    "and its glow is larger. 1 is the game's own; 2 (default) is twice as bright. Looks only: it does not change how flares decoy missiles.",
                    new AcceptableValueRange<float>(1f, 4f)));
            FlareVisualFade = config.Bind("Flares", "FadeAsItCools", true,
                "On (default): a flare's light and glow fade as it cools, on the same curve as its heat, so you can see how much pull it has left. " +
                "It stays bright for most of its burn and dims quickly at the end. Off: full brightness until it goes out, as in the base game.");
            FlareFlicker = config.Bind("Flares", "Flicker", 1f,
                new ConfigDescription("How much a flare's light flickers: a slight shimmer while it burns hot, growing as it gutters out. " +
                    "1 (default) is normal, 2 is stronger, 0 turns it off. Looks only.",
                    new AcceptableValueRange<float>(0f, 2f)));
            FlareBetweenBonus = config.Bind("Flares", "BetweenBonus", 2f,
                new ConfigDescription("How much more a flare dazzles an IR missile when it sits between the missile and the aircraft. 2 (default) is double for a flare straight " +
                    "on the line to the missile, easing back to the game's own value for a flare off to the side or behind the aircraft. 1 turns it off.",
                    new AcceptableValueRange<float>(1f, 4f)));
            FlareHeatUntilBurnout = config.Bind("Flares", "HeatUntilBurnout", true,
                "On (default): a flare counts as part of your aircraft's heat until it burns out, not only for its first 100 m, and it cools as it burns: " +
                "full heat at release, fading to nothing at burnout. A heat-seeker launched at you can pick a hot flare instead of your engines, and a missile " +
                "already tracking you keeps feeling the pull of every burning flare (see LingerPull). Off: the game's own rule.");
            FlareLinger = config.Bind("Flares", "LingerPull", 1f,
                new ConfigDescription("How hard a burning flare keeps dazzling a heat-seeker that is tracking you, on top of the dazzle when it is released. " +
                    "1 (default): over its whole burn a flare adds up to one more release's worth, less as it cools and less once it is no longer between the missile " +
                    "and you. 0 keeps only the release dazzle. Needs HeatUntilBurnout on.",
                    new AcceptableValueRange<float>(0f, 4f)));
            AngelWings = config.Bind("Angel wings", "AngelWings", AngelWingsMode.Mercator,
                "One press of the countermeasure button pours out an AC-130 style salvo: two dense streams that droop into wings and one straight down as the tail. " +
                "Holding the button keeps it going. Mercator (default): on the C-75 Mercator only. AllAircraft: on anything you fly. Off: the game's own pattern. " +
                "Single player only, and only for your own aircraft.");
            AngelVolleys = config.Bind("Angel wings", "Volleys", 12,
                new ConfigDescription("How long one salvo is. Each volley uses 2 flares of your ammunition, so 12 (default) uses 24 of the Mercator's 120.",
                    new AcceptableValueRange<int>(1, 60)));
            AngelInterval = config.Bind("Angel wings", "VolleyInterval", 0.1f,
                new ConfigDescription("Seconds per volley. 0.1 (default) makes 12 volleys last 1.2 seconds.", new AcceptableValueRange<float>(0.04f, 1f)));
            AngelDensity = config.Bind("Angel wings", "Density", 2,
                new ConfigDescription("Flares per stream in each volley. 2 (default) puts 72 in the air per salvo. The ones beyond your ammunition are for looks: " +
                    "they do not decoy missiles. Lower it if a salvo costs too much frame rate.", new AcceptableValueRange<int>(1, 5)));
            AngelSpeed = config.Bind("Angel wings", "WingSpeed", 70f,
                new ConfigDescription("How fast the side streams leave the aircraft, in m/s: higher makes wider, flatter wings. 70 (default). The Mercator's own launchers do 20.",
                    new AcceptableValueRange<float>(20f, 120f)));
            AngelTailSpeed = config.Bind("Angel wings", "TailSpeed", 60f,
                new ConfigDescription("How fast the tail stream leaves the aircraft, in m/s: higher makes a longer tail. 60 (default).",
                    new AcceptableValueRange<float>(5f, 120f)));
            AngelSmoke = config.Bind("Angel wings", "SmokeDensity", 3f,
                new ConfigDescription("How much thicker the smoke is for each flare's first two seconds. 3 (default); 1 is the game's own. Only with the game's own look (Simulated off). Lower it if a salvo costs too much frame rate.",
                    new AcceptableValueRange<float>(1f, 8f)));
            LookSimulated = config.Bind("Look", "Simulated", true,
                "On (default): flares and their smoke trails are drawn from gas simulations made in Blender. Off: the game's own sprites. Looks only. " +
                "Turned on in mid-flight, it starts with the next flares.");
            LookSmokeAmount = config.Bind("Look", "SmokeAmount", 1f,
                new ConfigDescription("How thick the simulated smoke is. 1 (default) is true to life, 0 leaves only the burning flare.", new AcceptableValueRange<float>(0f, 2f)));
            LookSmokeSeconds = config.Bind("Look", "SmokeSeconds", 20f,
                new ConfigDescription("Seconds until the simulated smoke has faded away. 20 (default). Lower it if salvos cost too much frame rate.",
                    new AcceptableValueRange<float>(5f, 60f)));
            LookMost = config.Bind("Look", "MostTrails", 400,
                new ConfigDescription("How many flares and smoke trails are drawn at once. 400 (default). Beyond that the oldest smoke goes first. " +
                    "Burning flares always have the simulated look, however many there are.", new AcceptableValueRange<int>(50, 600)));
            LookWake = config.Bind("Look", "WakeStrength", 2f,
                new ConfigDescription("How strongly the air behind a plane curls the smoke of its flares: the vortices off its wingtips roll it up, and between them it sinks. " +
                    "It follows from each plane's weight, wingspan and speed. Helicopters blow the smoke down with their rotors. 1 is true to life, 2 (default) shows it sooner, 0 turns it off.", new AcceptableValueRange<float>(0f, 3f)));
            LookPops = config.Bind("Look", "SparkPops", 0.15f,
                new ConfigDescription("How many launches come with a quick pop of burning sparks at the dispenser. 0.15 (default) is about one flare in seven, 0 is none, 1 is every one.",
                    new AcceptableValueRange<float>(0f, 1f)));
            file = config;
            LookDebugLog = config.Bind("Look", "DebugLog", false, "Log how many flares and trails there are and what they cost, every ten seconds.");
        }
#endif

        // The main slider, and under it the list with one for each aircraft.
        private static PerAircraft PerCraft(ConfigFile config, string section, bool amount, System.Func<int> order)
        {
            string name = amount ? "Flare amount" : "Flare ejection force";
            ConfigEntry<float> main = config.Bind(section, name, 1f, new ConfigDescription(amount
                ? "How many flares every aircraft carries. 1 is the game's own, 2 is twice as many, 0 is none. Counts from the next aircraft or rearm on. Single player only."
                : "How hard flares are thrown out, for every aircraft. 1 is the game's own. Counts at once. Single player only.",
                new AcceptableValueRange<float>(0f, amount ? FlareLoad.MostAmount : FlareLoad.MostForce), new ConfigurationManagerAttributes { Order = order() }));
            var made = new PerAircraft(config, main, amount ? "Flare amount per aircraft" : "Flare ejection force per aircraft", name, amount ? FlareLoad.MostAmount : FlareLoad.MostForce,
                amount ? AircraftList.Flares : AircraftList.Speed);
            config.Bind(section, name + " list", false, new ConfigDescription("Only the button in the settings window that opens the list of aircraft. Does nothing here.", null,
                new ConfigurationManagerAttributes { Order = order(), HideSettingName = true, HideDefaultButton = true, CustomDrawer = made.Draw }));
            return made;
        }
    }

    // Read by the Configuration Manager plugin, by these names; without that plugin it does nothing.
    internal sealed class ConfigurationManagerAttributes
    {
        public int? Order;
        public bool? IsAdvanced;
        public bool? Browsable;
        public bool? HideSettingName;
        public bool? HideDefaultButton;
        public System.Action<ConfigEntryBase> CustomDrawer;
    }
}
