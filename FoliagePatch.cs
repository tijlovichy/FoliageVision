using EFT;
using HarmonyLib;
using SAIN.SAINComponent.Classes.EnemyClasses;
using UnityEngine;
using System.Runtime.CompilerServices;

namespace tijlovichy.FoliageVision
{
    // Hook: run our code right AFTER SAIN's EnemyVisionClass.TickEnemy
    // (the method that updates whether a bot can see one enemy).
    [HarmonyPatch(typeof(EnemyVisionClass), nameof(EnemyVisionClass.TickEnemy))]
    public static class FoliagePatch
    {
        // SAIN keeps the enemy's Player "protected" (hidden), so we grab it this way.
        private static readonly AccessTools.FieldRef<EnemyBase, Player> EnemyPlayerRef =
            AccessTools.FieldRefAccess<EnemyBase, Player>("<EnemyPlayer>k__BackingField");
        // Each bot gets its own "memory": when it last rolled the dice, and what came out.
        private class RollState
        {
            public float LastRollTime = -999f;
            public bool LastResult;
        }

        // A table that links each bot's vision to its own RollState.
        // (Entries are cleaned up automatically when a bot dies.)
        private static readonly ConditionalWeakTable<EnemyVisionClass, RollState> States = new ConditionalWeakTable<EnemyVisionClass, RollState>();
        
        // SAIN's "CanBeSeen" can't normally be changed from outside, so we grab its setter.
        private static readonly System.Action<EnemyPartsClass, bool> SetCanBeSeen = AccessTools.MethodDelegate<System.Action<EnemyPartsClass, bool>>(AccessTools.PropertySetter(typeof(EnemyPartsClass), nameof(EnemyPartsClass.CanBeSeen)));
        
        // Tell SAIN "this enemy CAN be seen" and let it redo its visibility decision.
        private static void MakeVisible(EnemyVisionClass vision, float now)
        {
            SetCanBeSeen(vision.EnemyParts, true);
            vision.UpdateVisibleState(now);
        }

        [HarmonyPostfix]
        public static void Postfix(EnemyVisionClass __instance)
        {
            Player enemyPlayer = EnemyPlayerRef(__instance);
            if (enemyPlayer == null)
                return;

            bool lineOfSight = __instance.EnemyParts.LineOfSight; // walls/terrain clear?
            bool vision      = __instance.EnemyParts.CanBeSeen;   // SAIN says visible?
            bool enemyIsHuman = !enemyPlayer.IsAI;                // is the enemy you?
            float now = Time.time;                                // seconds since game start
            float distance = Vector3.Distance(__instance.Player.Position, enemyPlayer.Position);
            RollState state = States.GetOrCreateValue(__instance);

            bool foliageonly = lineOfSight && !vision && enemyIsHuman;
            if (foliageonly && now - state.LastRollTime >= 1f)
            {
                state.LastRollTime = now;
                float chance = CalculateChance(distance, 10f, 50f);
                state.LastResult = UnityEngine.Random.value < chance;
                Plugin.LogSource.LogInfo($"Roll at {distance:0.0} m: chance {chance:0.00}, visible: {state.LastResult}");
            }
            if (foliageonly && state.LastResult)
            {
                MakeVisible(__instance, now); 
            }
        }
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