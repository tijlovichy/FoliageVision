using BepInEx.Configuration;

namespace tijlovichy.FoliageVision
{
    // ─────────────────────────────────────────────────────────────────────────
    // F12 settings (BepInEx Configuration Manager).
    //
    // Every tuning value lives here as a ConfigEntry. BepInEx saves them to
    // BepInEx/config/tijlovichy.FoliageVision.cfg, and the F12 menu edits them live: the next
    // frame uses the new value, no rebuild or restart needed.
    //
    // The rest of the code reads them through short properties (FoliageVisionCore.MaxDistance,
    // SuspicionMeter.BaseTimeToSpot, ...), so it reads the same as when these were constants.
    //
    // PLC analogy: these are the HMI setpoints. The logic reads the setpoint tags every scan;
    // the operator changes them on the panel without downloading a new program.
    // ─────────────────────────────────────────────────────────────────────────
    internal static class Settings
    {
        private const string General = "1. General";
        private const string Meter = "2. Suspicion meter";
        private const string Factors = "3. Meter factors";
        private const string Memory = "4. Spotted and memory";
        private const string Thick = "5. Thick foliage";
        private const string Squad = "6. Squad";
        private const string Rustle = "7. Rustling";
        private const string Cover = "8. Cover";

        // 1. General
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> DiagnosticLog;
        public static ConfigEntry<float> MinDistance;
        public static ConfigEntry<float> MaxDistance;

        // 2. Suspicion meter
        public static ConfigEntry<float> BaseTimeToSpot;
        public static ConfigEntry<float> DrainTime;
        public static ConfigEntry<float> ShotBonus;
        public static ConfigEntry<float> SuppressedShotBonus;

        // 3. Meter factors
        public static ConfigEntry<float> FarDistanceFactor;
        public static ConfigEntry<float> FullThickness;
        public static ConfigEntry<float> ThickFactor;
        public static ConfigEntry<float> ProneFactor;
        public static ConfigEntry<float> CrouchFactor;
        public static ConfigEntry<float> StillSpeed;
        public static ConfigEntry<float> StillFactor;
        public static ConfigEntry<float> SprintSpeed;
        public static ConfigEntry<float> SprintFactor;
        public static ConfigEntry<float> NightFactor;
        public static ConfigEntry<float> NightVisionFactor;
        public static ConfigEntry<float> FlashlightNightFactor;
        public static ConfigEntry<float> FlashlightDayFactor;

        // 4. Spotted and memory
        public static ConfigEntry<float> ForgetDelay;
        public static ConfigEntry<float> ResumeSuspicion;
        public static ConfigEntry<float> MemoryTime;
        public static ConfigEntry<int> RepeatSpotCount;
        public static ConfigEntry<float> RepeatSpotMultiplier;
        public static ConfigEntry<float> AcquireGrace;
        public static ConfigEntry<float> FoliageMemory;

        // 5. Thick foliage
        public static ConfigEntry<float> MaxSeeThrough;
        public static ConfigEntry<float> ScatterStart;
        public static ConfigEntry<float> MaxScatter;
        public static ConfigEntry<float> ScatterInterval;

        // 6. Squad
        public static ConfigEntry<bool> SquadShare;
        public static ConfigEntry<float> SquadShareRange;

        // 7. Rustling
        public static ConfigEntry<float> RustleRate;
        public static ConfigEntry<float> RustleSpeed;
        public static ConfigEntry<float> RustleRange;
        public static ConfigEntry<float> RustleCap;

        // 8. Cover
        public static ConfigEntry<bool> CoverPriority;
        public static ConfigEntry<float> FoliageCoverPenalty;

        private static int _order = 1000;   // Configuration Manager shows higher Order first

        public static void Bind(ConfigFile config)
        {
            // 1. General
            Enabled = Bool(config, General, "Enabled", true,
                "Turn the mod on or off. Off: bots treat foliage exactly as plain SAIN does.");
            DiagnosticLog = Bool(config, General, "Diagnostic log", false,
                "Write a [Diag] line per nearby bot per second, plus how each new collider was classified. For tuning; costs a little performance.");
            MinDistance = Float(config, General, "Close distance (m)", 10f, 0f, 50f,
                "Up to this distance the distance factor is 1 (no slowdown).");
            MaxDistance = Float(config, General, "Max distance (m)", 50f, 10f, 200f,
                "Beyond this distance bots never spot you in foliage, and a spotted bot loses you.");

            // 2. Suspicion meter
            BaseTimeToSpot = Float(config, Meter, "Base time to spot (s)", 3f, 0.5f, 30f,
                "Seconds to fill the meter with every factor at 1 (10 m, thin bush, standing, walking, daylight).");
            DrainTime = Float(config, Meter, "Drain time (s)", 10f, 1f, 120f,
                "Seconds for a full meter to empty while the bot isn't looking at you.");
            ShotBonus = Float(config, Meter, "Shot bonus", 0.6f, 0f, 1f,
                "Meter added for each shot a bot sees you fire from foliage.");
            SuppressedShotBonus = Float(config, Meter, "Suppressed shot bonus", 0.3f, 0f, 1f,
                "Same, with a suppressor.");

            // 3. Meter factors
            FarDistanceFactor = Float(config, Factors, "Far distance factor", 0.15f, 0.01f, 1f,
                "Fill speed at max distance (1 at close distance, linear in between).");
            FullThickness = Float(config, Factors, "Full thickness (m)", 2f, 0.5f, 10f,
                "Metres of foliage that count as 'very thick' for the meter.");
            ThickFactor = Float(config, Factors, "Thick foliage factor", 0.25f, 0.01f, 1f,
                "Fill speed at full thickness or more (1 at 0 m, linear in between).");
            ProneFactor = Float(config, Factors, "Prone factor", 0.4f, 0.01f, 2f, "Fill speed while you are prone.");
            CrouchFactor = Float(config, Factors, "Crouch factor", 0.7f, 0.01f, 2f, "Fill speed while you are crouched.");
            StillSpeed = Float(config, Factors, "Still speed (m/s)", 0.3f, 0f, 2f, "Below this speed you count as standing still.");
            StillFactor = Float(config, Factors, "Still factor", 0.5f, 0.01f, 2f, "Fill speed while you stand still.");
            SprintSpeed = Float(config, Factors, "Sprint speed (m/s)", 5f, 1f, 10f, "Speed that counts as full sprint.");
            SprintFactor = Float(config, Factors, "Sprint factor", 3f, 1f, 10f,
                "Fill speed at sprint speed (1 just above still speed, linear in between).");
            NightFactor = Float(config, Factors, "Night factor", 0.3f, 0.01f, 1f, "Fill speed at full darkness.");
            NightVisionFactor = Float(config, Factors, "Night vision factor", 0.8f, 0.01f, 1f,
                "Minimum light factor when the bot uses night vision.");
            FlashlightNightFactor = Float(config, Factors, "Flashlight factor at night", 3f, 1f, 10f,
                "Multiplier while your white light is on at night (or IR light and the bot has NVGs).");
            FlashlightDayFactor = Float(config, Factors, "Flashlight factor by day", 1.5f, 1f, 10f,
                "Same, in daylight.");

            // 4. Spotted and memory
            ForgetDelay = Float(config, Memory, "Forget delay (s)", 2f, 0.5f, 10f,
                "A spotted bot loses you after this long without seeing you.");
            ResumeSuspicion = Float(config, Memory, "Remembered suspicion", 0.5f, 0f, 0.99f,
                "Meter value after a bot loses you. It stays at least this high while the bot remembers you.");
            MemoryTime = Float(config, Memory, "Memory time (s)", 300f, 0f, 1800f,
                "How long a bot remembers you after losing you. Afterwards the meter drains to 0 and the spot count resets.");
            RepeatSpotCount = Int(config, Memory, "Repeat spots needed", 2, 1, 10,
                "After the bot has spotted you this many times (within its memory), its meter fills faster.");
            RepeatSpotMultiplier = Float(config, Memory, "Repeat spot multiplier", 1.5f, 1f, 5f,
                "Fill speed multiplier for a bot that has spotted you 'Repeat spots needed' times.");
            AcquireGrace = Float(config, Memory, "Acquire grace (s)", 3f, 0f, 10f,
                "After the meter fills, EFT gets this long to confirm sight before the forget delay can reset it.", advanced: true);
            FoliageMemory = Float(config, Memory, "Foliage hit memory (s)", 0.5f, 0.1f, 2f,
                "A ray blocked only by foliage counts as 'hidden in foliage' for this long.", advanced: true);

            // 5. Thick foliage
            MaxSeeThrough = Float(config, Thick, "Max see-through (m)", 8f, 1f, 10f,
                "More foliage than this: nobody sees through it, and a spotted bot loses you.");
            ScatterStart = Float(config, Thick, "Scatter start (m)", 2f, 0f, 10f,
                "Metres of foliage before a spotted bot's aim starts to scatter.");
            MaxScatter = Float(config, Thick, "Max scatter (m)", 1f, 0f, 3f,
                "Aim error radius around you at max see-through thickness (linear from scatter start).");
            ScatterInterval = Float(config, Thick, "Scatter interval (s)", 0.4f, 0.1f, 2f,
                "How often the bot picks a new random aim error.", advanced: true);

            // 6. Squad
            SquadShare = Bool(config, Squad, "Squad shares spots", true,
                "When a bot spots you, its squadmates nearby start remembering you too (meter held at 'Remembered suspicion' for 'Memory time').");
            SquadShareRange = Float(config, Squad, "Squad share range (m)", 30f, 5f, 150f,
                "Only squadmates within this distance of the bot that spotted you are told.");

            // 7. Rustling
            RustleRate = Float(config, Rustle, "Rustle rate (/s)", 0.15f, 0f, 1f,
                "Meter added per second while you move through foliage near a bot, even when it looks away. 0 = off.");
            RustleSpeed = Float(config, Rustle, "Rustle speed (m/s)", 1f, 0.1f, 5f,
                "Moving slower than this through foliage makes no noise.");
            RustleRange = Float(config, Rustle, "Rustle range (m)", 25f, 1f, 50f,
                "Bots farther away don't hear it. Full rate up to 'Close distance', fading to 0 at this range.");
            RustleCap = Float(config, Rustle, "Rustle max suspicion", 0.75f, 0f, 0.95f,
                "Noise alone fills the meter only this far: the bot still has to see you to spot you.");

            // 8. Cover
            CoverPriority = Bool(config, Cover, "Prefer solid cover", true,
                "Bots looking for cover check solid objects before bushes, so a shrub is only used when nothing solid is close.");
            FoliageCoverPenalty = Float(config, Cover, "Foliage cover penalty (m)", 15f, 0f, 50f,
                "A bush counts as this many metres farther away than it is when the bot ranks cover.");
        }

        private static ConfigEntry<float> Float(ConfigFile config, string section, string key, float value,
            float min, float max, string description, bool advanced = false) =>
            config.Bind(section, key, value, new ConfigDescription(description,
                new AcceptableValueRange<float>(min, max), Attributes(advanced)));

        private static ConfigEntry<int> Int(ConfigFile config, string section, string key, int value,
            int min, int max, string description) =>
            config.Bind(section, key, value, new ConfigDescription(description,
                new AcceptableValueRange<int>(min, max), Attributes(false)));

        private static ConfigEntry<bool> Bool(ConfigFile config, string section, string key, bool value, string description) =>
            config.Bind(section, key, value, new ConfigDescription(description, null, Attributes(false)));

        private static ConfigurationManagerAttributes Attributes(bool advanced) =>
            new ConfigurationManagerAttributes { Order = _order--, IsAdvanced = advanced };
    }

    // Configuration Manager looks this class up by name and reads these fields: Order sorts entries
    // inside a section (the order they are bound in), IsAdvanced hides an entry until
    // "Advanced settings" is ticked in the F12 menu.
#pragma warning disable 0649
    internal sealed class ConfigurationManagerAttributes
    {
        public int? Order;
        public bool? IsAdvanced;
    }
#pragma warning restore 0649
}
