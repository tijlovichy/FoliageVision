using EFT;
using HarmonyLib;
using SAIN.SAINComponent.Classes.EnemyClasses;
using UnityEngine;
using System.Runtime.CompilerServices;

namespace tijlovichy.FoliageVision
{
    // ─────────────────────────────────────────────────────────────────────────
    // PLC analogy for this whole file:
    //  - Postfix() is one rung (or one network) that runs every "scan".
    //    Here a scan is SAIN updating one bot's view of one enemy, many times a second.
    //  - RollState is an instance data block: one per bot/enemy pair.
    //  - Spotted is a latch (SET/RESET coil).
    //  - Comparing against LastRollTime / LastFoliageTime works like a timer.
    // ─────────────────────────────────────────────────────────────────────────

    // Hook: run our code right AFTER SAIN's EnemyVisionClass.TickEnemy
    // (the method that updates whether a bot can see one enemy).
    [HarmonyPatch(typeof(EnemyVisionClass), nameof(EnemyVisionClass.TickEnemy))]
    public static class FoliagePatch
    {
        // ── Tuning (hard-coded for now; later these become F12 config entries) ──
        private const float MinDistance = 10f;    // closer than this: 100% chance
        private const float MaxDistance = 50f;    // farther than this: 0% chance
        private const float RollInterval = 1f;    // seconds between dice rolls while not yet spotted
        private const float ForgetDelay = 2f;     // seconds out of the foliage-only state before the latch resets

        // Diagnostic logging: once per second, for every bot within MaxDistance that is tracking you,
        // write what that bot's checks say. Turn off (false) once the mod works.
        private const bool DiagnosticLog = true;

        // SAIN keeps the enemy's Player "protected" (hidden), so we grab it this way.
        private static readonly AccessTools.FieldRef<EnemyBase, Player> EnemyPlayerRef =
            AccessTools.FieldRefAccess<EnemyBase, Player>("<EnemyPlayer>k__BackingField");

        // Memory per bot/enemy pair (the "instance data block").
        private class RollState
        {
            public float LastRollTime = -999f;    // when we last rolled the dice
            public float LastFoliageTime = -999f; // last time we saw the "hidden only by foliage" condition
            public bool Spotted;                  // the latch: the bot has spotted you in the foliage
            public float LastDiagTime = -999f;    // when we last wrote a diagnostic line
            public float LastFarLogTime = -999f;  // when we last logged "hidden, but too far to roll"
        }

        // Set once the patch has run at least one time (used for the "hook active" log line).
        private static bool _hookAnnounced;

        // Links each bot's vision object to its own RollState.
        // Entries disappear by themselves once SAIN throws the vision object away.
        private static readonly ConditionalWeakTable<EnemyVisionClass, RollState> States =
            new ConditionalWeakTable<EnemyVisionClass, RollState>();

        // SAIN only lets SAIN itself change "CanBeSeen" (private setter).
        // These two lines grab those setters so we can write to them anyway:
        // one for the overall value, one for each body part.
        private static readonly System.Action<EnemyPartsClass, bool> SetCanBeSeen =
            AccessTools.MethodDelegate<System.Action<EnemyPartsClass, bool>>(
                AccessTools.PropertySetter(typeof(EnemyPartsClass), nameof(EnemyPartsClass.CanBeSeen)));

        private static readonly System.Action<EnemyPartDataClass, bool> SetPartCanBeSeen =
            AccessTools.MethodDelegate<System.Action<EnemyPartDataClass, bool>>(
                AccessTools.PropertySetter(typeof(EnemyPartDataClass), nameof(EnemyPartDataClass.CanBeSeen)));

        // Same trick for "CanShoot". SAIN only fires when the enemy is visible AND CanShoot.
        // CanShoot comes from a separate ray fired from the gun muzzle, and foliage blocks that ray too.
        // (In Tarkov, bullets go straight through bushes, so letting the bot fire is realistic.)
        private static readonly System.Action<EnemyPartsClass, bool> SetCanShoot =
            AccessTools.MethodDelegate<System.Action<EnemyPartsClass, bool>>(
                AccessTools.PropertySetter(typeof(EnemyPartsClass), nameof(EnemyPartsClass.CanShoot)));

        private static readonly System.Action<EnemyPartDataClass, bool> SetPartCanShoot =
            AccessTools.MethodDelegate<System.Action<EnemyPartDataClass, bool>>(
                AccessTools.PropertySetter(typeof(EnemyPartDataClass), nameof(EnemyPartDataClass.CanShoot)));

        // Tell SAIN "this enemy CAN be seen, and CAN be shot at".
        // Every body part with a clear line of sight gets both flags,
        // because SAIN's spotting speed, aim accuracy and target choice count PARTS,
        // not just the overall flags.
        private static void MakeVisible(EnemyVisionClass vision, float now)
        {
            bool anyPart = false;
            foreach (EnemyPartDataClass part in vision.EnemyParts.PartsArray)
            {
                if (part.LineOfSight)
                {
                    SetPartCanBeSeen(part, true);
                    SetPartCanShoot(part, true);
                    anyPart = true;
                }
            }
            SetCanBeSeen(vision.EnemyParts, true);
            if (anyPart)
            {
                SetCanShoot(vision.EnemyParts, true);
            }
            vision.UpdateVisibleState(now);
        }

        // The rung. Runs every time SAIN finishes TickEnemy for one bot/enemy pair.
        [HarmonyPostfix]
        public static void Postfix(EnemyVisionClass __instance)
        {
            // Diagnostic: confirm once that SAIN is actually calling our hook.
            if (!_hookAnnounced)
            {
                _hookAnnounced = true;
                Plugin.LogSource.LogInfo("Hook active: SAIN TickEnemy is being patched");
            }

            Player enemyPlayer = EnemyPlayerRef(__instance);
            if (enemyPlayer == null)
                return;                                           // no enemy: skip this rung

            // ── Read inputs (like reading your I/O at the start of the scan) ──
            bool lineOfSight  = __instance.EnemyParts.LineOfSight; // walls/terrain clear?
            bool vision       = __instance.EnemyParts.CanBeSeen;   // SAIN says visible?
            bool enemyIsHuman = !enemyPlayer.IsAI;                 // is the enemy you?
            float now = Time.time;                                 // seconds since game start
            float distance = Vector3.Distance(__instance.Player.Position, enemyPlayer.Position);
            RollState state = States.GetOrCreateValue(__instance);

            // Condition: walls/terrain don't block, but SAIN still says "not visible" → foliage is hiding you.
            bool foliageOnly = lineOfSight && !vision && enemyIsHuman;

            // ── Latch reset ──
            // While the condition is true, keep refreshing the timestamp.
            // Once it has been false for ForgetDelay seconds, RESET the latch.
            // (Like a TOF off-delay timer driving a reset coil.)
            if (foliageOnly)
            {
                state.LastFoliageTime = now;
            }
            else if (state.Spotted && now - state.LastFoliageTime > ForgetDelay)
            {
                state.Spotted = false;
                // The reason tells us WHY: lineOfSight=False means something solid (or thick foliage
                // that SAIN treats as solid) is in the way; visible=True means SAIN now sees you normally.
                Plugin.LogSource.LogInfo($"Lost you at {distance:0.0} m: latch reset (lineOfSight={lineOfSight}, visible={vision})");
            }

            // ── Latch set ──
            // Only roll while NOT spotted yet, at most once per RollInterval.
            // A win SETs the latch, and it stays set (no more re-rolls) until the reset above.
            // Beyond MaxDistance the chance is 0% anyway, so skip the roll (and its log line).
            // Diagnostic: hidden by foliage but too far to roll. At most one line per bot every 5 s.
            if (foliageOnly && distance > MaxDistance && now - state.LastFarLogTime >= 5f)
            {
                state.LastFarLogTime = now;
                Plugin.LogSource.LogInfo($"Hidden by foliage at {distance:0.0} m: beyond {MaxDistance} m, no roll");
            }

            if (foliageOnly && !state.Spotted && distance <= MaxDistance && now - state.LastRollTime >= RollInterval)
            {
                state.LastRollTime = now;
                float chance = CalculateChance(distance, MinDistance, MaxDistance);
                state.Spotted = UnityEngine.Random.value < chance;
                Plugin.LogSource.LogInfo($"Roll at {distance:0.0} m: chance {chance:0.00}, spotted: {state.Spotted}");
            }

            // ── Output ──
            if (foliageOnly && state.Spotted)
            {
                MakeVisible(__instance, now);
            }

            // ── Diagnostic (like watching the I/O table online) ──
            // If NO "[Diag]" line ever shows up while a bot is near you, that bot is not
            // tracking you as an enemy at all, so SAIN never runs this code for that pair.
            if (DiagnosticLog && enemyIsHuman && distance <= MaxDistance && now - state.LastDiagTime >= 1f)
            {
                state.LastDiagTime = now;
                string botName = __instance.Player?.Profile?.Nickname ?? "?";
                Plugin.LogSource.LogInfo(
                    $"[Diag] {botName} -> you at {distance:0.0} m: " +
                    $"inViewCone={__instance.Angles.CanBeSeen}, lineOfSight={lineOfSight}, visionRay={vision}, " +
                    $"foliageOnly={foliageOnly}, spotted={state.Spotted}, " +
                    $"sainVisible={__instance.IsVisible}, canShoot={__instance.EnemyParts.CanShoot}");
            }
        }

        // Straight line: 100% at MinDistance or closer, 0% at MaxDistance or farther.
        public static float CalculateChance(float distance, float minDistance, float maxDistance)
        {
            if (distance < minDistance)
            {
                return 1f;
            }
            if (distance > maxDistance)
            {
                return 0f;
            }
            float fraction = (distance - minDistance) / (maxDistance - minDistance);
            return 1f - fraction;
        }
    }
}
