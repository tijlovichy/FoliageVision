using EFT;
using SAIN.Components;
using SAIN.SAINComponent.Classes.EnemyClasses;
using UnityEngine;

namespace tijlovichy.FoliageVision
{
    // ─────────────────────────────────────────────────────────────────────────
    // The suspicion meter: how fast a bot "fills up" noticing you in foliage.
    //
    //   rate per second = 1 / BaseTimeToSpot × distance × thickness × stance × movement × light × repeat
    //
    // Every factor is 1.0 for "neutral" (10 m, thin bush, standing, walking slowly, daylight).
    // Below 1 = harder to spot, above 1 = easier. Each one is its own small function,
    // so you can tune or log them separately. (PLC analogy: an integrator with a variable gain.)
    // repeat = RepeatSpotMultiplier once the bot has spotted you RepeatSpotCount times, else 1.
    //
    // On top of that (in LatchPatch): moving through foliage near a bot adds RustleRate per second even
    // when it looks away, but only up to RustleCap; and a squadmate's spot starts this bot's memory.
    //
    // Example: 10 m, thin bush, standing still, day -> 1/3 × 0.5 (still) = 0.17/s -> ~6 s to spot.
    //          Same but prone in a 2 m thick bush   -> × 0.4 × 0.25        -> ~60 s.
    // ─────────────────────────────────────────────────────────────────────────
    internal static class SuspicionMeter
    {
        // ── Tuning: read live from the F12 settings (Settings.cs) ──
        public static float BaseTimeToSpot => Settings.BaseTimeToSpot.Value; // seconds to fill at all-neutral factors
        public static float DrainTime => Settings.DrainTime.Value; // seconds to drain from full to empty
        public static float ResumeSuspicion => Settings.ResumeSuspicion.Value; // meter after the latch resets (bot stays suspicious)
        public static float MemoryTime => Settings.MemoryTime.Value; // seconds the bot remembers you: the meter holds at ResumeSuspicion

        public static float FarDistanceFactor => Settings.FarDistanceFactor.Value; // factor at MaxDistance (1.0 at MinDistance or closer)

        public static float FullThickness => Settings.FullThickness.Value; // metres of foliage that count as "very thick"
        public static float ThickFactor => Settings.ThickFactor.Value; // factor at FullThickness or more

        public static float ProneFactor => Settings.ProneFactor.Value;
        public static float CrouchFactor => Settings.CrouchFactor.Value;

        public static float StillSpeed => Settings.StillSpeed.Value; // m/s, below this you count as standing still
        public static float StillFactor => Settings.StillFactor.Value;
        public static float SprintSpeed => Settings.SprintSpeed.Value; // m/s
        public static float SprintFactor => Settings.SprintFactor.Value; // factor at SprintSpeed (1.0 just above StillSpeed)

        public static float NightFactor => Settings.NightFactor.Value; // at full darkness (SAIN's visibility ratio 0)
        public static float NightVisionFactor => Settings.NightVisionFactor.Value; // minimum light factor when the bot wears active NVGs
        public static float FlashlightNightFactor => Settings.FlashlightNightFactor.Value; // your white light on, at night...
        public static float FlashlightDayFactor => Settings.FlashlightDayFactor.Value; // ...and in daylight

        public static float ShotBonus => Settings.ShotBonus.Value; // meter added per shot the bot sees
        public static float SuppressedShotBonus => Settings.SuppressedShotBonus.Value;

        // Fill speed multiplier for a bot that has spotted you RepeatSpotCount times while remembering you.
        public static float Repeat(BotEnemyState state) =>
            state.SpotCount >= Settings.RepeatSpotCount.Value ? Settings.RepeatSpotMultiplier.Value : 1f;

        // The lowest the meter may drain to: half while the bot remembers you, else empty.
        // (PLC analogy: a TOF timer started at the latch reset; while it runs, a MAX block holds the integrator at 0.5.)
        public static float Floor(BotEnemyState state, float now) =>
            now < state.MemoryUntil ? ResumeSuspicion : 0f;

        public static float Distance(float distance)
        {
            float min = FoliageVisionCore.MinDistance, max = FoliageVisionCore.MaxDistance;
            return Mathf.Lerp(1f, FarDistanceFactor, Mathf.InverseLerp(min, max, distance));
        }

        public static float Thickness(float metres) =>
            Mathf.Lerp(1f, ThickFactor, Mathf.InverseLerp(0f, FullThickness, metres));

        public static float Stance(Player player)
        {
            if (player.IsInPronePose)
                return ProneFactor;
            if (player.Pose == EPlayerPose.Duck)
                return CrouchFactor;
            return 1f;
        }

        public static float Movement(float speed)
        {
            if (speed < StillSpeed)
                return StillFactor;
            return Mathf.Lerp(1f, SprintFactor, Mathf.InverseLerp(StillSpeed, SprintSpeed, speed));
        }

        // Daylight from SAIN's own time-of-day calculation (1 = full day, 0 = darkest night),
        // bot night vision, and your flashlight (SAIN tracks that per player).
        public static float Light(Enemy enemy, BotOwner bot)
        {
            float daylight = BotManagerComponent.Instance?.TimeVision?.VisibilityRatio ?? 1f;
            float factor = Mathf.Lerp(NightFactor, 1f, daylight);

            bool botHasNvg = bot?.NightVision != null && bot.NightVision.UsingNow;
            if (botHasNvg)
                factor = Mathf.Max(factor, NightVisionFactor);

            var light = enemy?.EnemyPlayerComponent?.Flashlight;
            if (light != null && (light.WhiteLight || (light.IRLight && botHasNvg)))
                factor *= Mathf.Lerp(FlashlightNightFactor, FlashlightDayFactor, daylight);

            return factor;
        }

        public static float ShotBonusFor(Enemy enemy)
        {
            bool suppressed = enemy?.EnemyPlayerComponent?.Equipment?.CurrentWeaponInfo?.HasSuppressor == true;
            return suppressed ? SuppressedShotBonus : ShotBonus;
        }
    }
}
