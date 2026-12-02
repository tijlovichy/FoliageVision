using EFT;
using HarmonyLib;
using SAIN.SAINComponent.Classes.EnemyClasses;
using UnityEngine;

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

        // Remembers when we last wrote a log line (like a timer's accumulated value).
        private static float lastLogTime;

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

            bool foliageonly = lineOfSight && !vision && enemyIsHuman;
            if (foliageonly && now - lastLogTime >= 1f)
            {
                lastLogTime = now;
                Plugin.LogSource.LogInfo($"Foliage blocks vision at {distance:0.0} m"); 
            }
        }
        public static void CalculateChance(float distance, float minDistance, float maxDistance)
        {
            
        }
    }
}