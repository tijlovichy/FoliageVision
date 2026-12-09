using EFT;
using SAIN.Components;
using SAIN.SAINComponent.Classes.EnemyClasses;
using UnityEngine;

namespace tijlovichy.FoliageVision
{
    // ─────────────────────────────────────────────────────────────────────────
    // The suspicion meter: how fast a bot "fills up" noticing you in foliage.
    //
    //   rate per second = 1 / BaseTimeToSpot × distance × thickness × stance × movement × light
    //
    // Every factor is 1.0 for "neutral" (10 m, thin bush, standing, walking slowly, daylight).
    // Below 1 = harder to spot, above 1 = easier. Each one is its own small function,
    // so you can tune or log them separately. (PLC analogy: an integrator with a variable gain.)
    //
    // Example: 10 m, thin bush, standing still, day -> 1/3 × 0.5 (still) = 0.17/s -> ~6 s to spot.
    //          Same but prone in a 2 m thick bush   -> × 0.4 × 0.25        -> ~60 s.
    // ─────────────────────────────────────────────────────────────────────────
    internal static class SuspicionMeter
    {
        // ── Tuning ──
        public const float BaseTimeToSpot = 3f;        // seconds to fill at all-neutral factors
        public const float DrainTime = 10f;            // seconds to drain from full to empty
        public const float ResumeSuspicion = 0.5f;     // meter after the latch resets (bot stays suspicious)
        public const float MemoryTime = 300f;          // seconds the bot remembers you: the meter holds at ResumeSuspicion

        public const float FarDistanceFactor = 0.15f;  // factor at MaxDistance (1.0 at MinDistance or closer)

        public const float FullThickness = 2f;         // metres of foliage that count as "very thick"
        public const float ThickFactor = 0.25f;        // factor at FullThickness or more

        public const float ProneFactor = 0.4f;
        public const float CrouchFactor = 0.7f;

        public const float StillSpeed = 0.3f;          // m/s, below this you count as standing still
        public const float StillFactor = 0.5f;
        public const float SprintSpeed = 5f;           // m/s
        public const float SprintFactor = 3f;          // factor at SprintSpeed (1.0 just above StillSpeed)

        public const float NightFactor = 0.3f;         // at full darkness (SAIN's visibility ratio 0)
        public const float NightVisionFactor = 0.8f;   // minimum light factor when the bot wears active NVGs
        public const float FlashlightNightFactor = 3f; // your white light on, at night...
        public const float FlashlightDayFactor = 1.5f; // ...and in daylight

        public const float ShotBonus = 0.6f;           // meter added per shot the bot sees
        public const float SuppressedShotBonus = 0.3f;

        // The lowest the meter may drain to: half while the bot remembers you, else empty.
        // (PLC analogy: a TOF timer started at the latch reset; while it runs, a MAX block holds the integrator at 0.5.)
        public static float Floor(BotEnemyState state, float now) =>
            now < state.MemoryUntil ? ResumeSuspicion : 0f;

        public static float Distance(float distance)
        {
            float min = FoliageVisionCore.MinDistance, max = FoliageVisionCore.MaxDistance;
            if (distance <= min)
                return 1f;
            return Mathf.Lerp(1f, FarDistanceFactor, (distance - min) / (max - min));
        }

        public static float Thickness(float metres) =>
            Mathf.Lerp(1f, ThickFactor, metres / FullThickness);   // Lerp clamps 0..1 for us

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
            return Mathf.Lerp(1f, SprintFactor, (speed - StillSpeed) / (SprintSpeed - StillSpeed));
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
