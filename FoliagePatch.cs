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
    //  - Comparing against saved timestamps works like a timer.
    //
    // v4 (6 Dec 2026): the in-game diagnostic showed that a bush blocks BOTH of SAIN's
    // rays (line-of-sight AND vision). So "line of sight clear but not visible" never
    // happened inside a real bush. We now cast our OWN ray and look at WHAT it hits:
    // if everything in the way is foliage (by object name), you count as "hidden by foliage".
    // ─────────────────────────────────────────────────────────────────────────

    [HarmonyPatch(typeof(EnemyVisionClass), nameof(EnemyVisionClass.TickEnemy))]
    public static class FoliagePatch
    {
        // ── Tuning (hard-coded for now; later these become F12 config entries) ──
        private const float MinDistance = 10f;      // closer than this: 100% chance
        private const float MaxDistance = 50f;      // farther than this: 0% chance (and no checks at all)
        private const float RollInterval = 1f;      // seconds between dice rolls while not yet spotted
        private const float ForgetDelay = 2f;       // seconds out of "hidden by foliage" before the latch resets
        private const float FoliageCheckInterval = 0.25f; // our own ray check, max 4x per second per bot

        // Diagnostic logging: once per second per bot within MaxDistance. Set to false once it works.
        private const bool DiagnosticLog = true;

        // Object names that count as see-through foliage (lower case, "contains" match).
        // Tree trunks, rocks, walls etc. are NOT in this list, so they still block.
        // If the diag log shows a bush name that blocks you ("blockedBy=..."), add a piece of it here.
        private static readonly string[] FoliageNames =
        {
            "bush", "filbert", "fibert", "plant", "grass", "fern", "shrub", "leaves", "foliage", "hedge"
        };

        private static readonly AccessTools.FieldRef<EnemyBase, Player> EnemyPlayerRef =
            AccessTools.FieldRefAccess<EnemyBase, Player>("<EnemyPlayer>k__BackingField");

        // Memory per bot/enemy pair (the "instance data block").
        private class RollState
        {
            public float LastRollTime = -999f;
            public float LastFoliageTime = -999f;
            public bool Spotted;
            public float LastDiagTime = -999f;
            public float LastCheckTime = -999f;     // when we last cast our own ray
            public bool LastCheckFoliageOnly;       // result of that ray check
            public string LastBlocker = "";         // name of the solid thing that blocked (for the diag log)
        }

        private static bool _hookAnnounced;

        private static readonly ConditionalWeakTable<EnemyVisionClass, RollState> States =
            new ConditionalWeakTable<EnemyVisionClass, RollState>();

        // Reusable buffer for the ray hits (avoids creating garbage every check).
        private static readonly RaycastHit[] HitBuffer = new RaycastHit[16];

        // ── Setters for SAIN's private properties (overall and per body part) ──
        private static readonly System.Action<EnemyPartsClass, bool> SetCanBeSeen =
            AccessTools.MethodDelegate<System.Action<EnemyPartsClass, bool>>(
                AccessTools.PropertySetter(typeof(EnemyPartsClass), nameof(EnemyPartsClass.CanBeSeen)));
        private static readonly System.Action<EnemyPartsClass, bool> SetCanShoot =
            AccessTools.MethodDelegate<System.Action<EnemyPartsClass, bool>>(
                AccessTools.PropertySetter(typeof(EnemyPartsClass), nameof(EnemyPartsClass.CanShoot)));
        private static readonly System.Action<EnemyPartsClass, bool> SetLineOfSight =
            AccessTools.MethodDelegate<System.Action<EnemyPartsClass, bool>>(
                AccessTools.PropertySetter(typeof(EnemyPartsClass), nameof(EnemyPartsClass.LineOfSight)));

        private static readonly System.Action<EnemyPartDataClass, bool> SetPartCanBeSeen =
            AccessTools.MethodDelegate<System.Action<EnemyPartDataClass, bool>>(
                AccessTools.PropertySetter(typeof(EnemyPartDataClass), nameof(EnemyPartDataClass.CanBeSeen)));
        private static readonly System.Action<EnemyPartDataClass, bool> SetPartCanShoot =
            AccessTools.MethodDelegate<System.Action<EnemyPartDataClass, bool>>(
                AccessTools.PropertySetter(typeof(EnemyPartDataClass), nameof(EnemyPartDataClass.CanShoot)));
        private static readonly System.Action<EnemyPartDataClass, bool> SetPartLineOfSight =
            AccessTools.MethodDelegate<System.Action<EnemyPartDataClass, bool>>(
                AccessTools.PropertySetter(typeof(EnemyPartDataClass), nameof(EnemyPartDataClass.LineOfSight)));

        // Is this object foliage? Checks the object's own name and its parent's name.
        private static bool IsFoliage(Transform t)
        {
            for (int level = 0; level < 2 && t != null; level++, t = t.parent)
            {
                string name = t.name.ToLowerInvariant();
                foreach (string f in FoliageNames)
                {
                    if (name.Contains(f))
                        return true;
                }
            }
            return false;
        }

        // Our own ray from the bot's eyes to one point on you, through the same layers
        // SAIN's line-of-sight ray uses. Returns true when there IS something in the way
        // and ALL of it is foliage. "blocker" gets the name of the first solid thing, if any.
        private static bool RayHitsOnlyFoliage(Vector3 from, Vector3 to, out string blocker)
        {
            blocker = "";
            Vector3 dir = to - from;
            float dist = dir.magnitude - 0.3f;   // stop just short of your body, so we don't hit you
            if (dist <= 0f)
                return false;

            int count = Physics.RaycastNonAlloc(from, dir.normalized, HitBuffer, dist,
                LayersMaskController.HighPolyWithTerrainNoGrassMask);
            if (count == 0)
                return false;                    // nothing in the way at all: not a foliage case

            for (int i = 0; i < count && i < HitBuffer.Length; i++)
            {
                Transform hit = HitBuffer[i].transform;
                if (hit != null && !IsFoliage(hit))
                {
                    blocker = hit.name;
                    return false;                // something solid (wall, rock, trunk...) is in the way
                }
            }
            return true;                         // only foliage in the way
        }

        // Check head and chest. If either is hidden only by foliage, it counts.
        private static bool CheckFoliageOnly(EnemyVisionClass vision, out string blocker)
        {
            blocker = "";
            Vector3 eye = vision.Bot.Transform.EyePosition;
            var parts = vision.EnemyParts.Parts;
            foreach (EBodyPart bodyPart in CheckedParts)
            {
                if (!parts.TryGetValue(bodyPart, out EnemyPartDataClass part))
                    continue;                                        // part missing: skip it

                bool onlyFoliage = RayHitsOnlyFoliage(eye, part.Transform.position, out string partBlocker);
                if (onlyFoliage)
                    return true;                                     // one part hidden only by foliage is enough

                if (blocker == "")
                    blocker = partBlocker;                           // remember what blocked, for the log
            }
            return false;
        }

        private static readonly EBodyPart[] CheckedParts = { EBodyPart.Head, EBodyPart.Chest };

        // Tell SAIN: line of sight, can be seen, can be shot at, for every body part and overall.
        private static void MakeVisible(EnemyVisionClass vision, float now)
        {
            foreach (EnemyPartDataClass part in vision.EnemyParts.PartsArray)
            {
                SetPartLineOfSight(part, true);
                SetPartCanBeSeen(part, true);
                SetPartCanShoot(part, true);
            }
            SetLineOfSight(vision.EnemyParts, true);
            SetCanBeSeen(vision.EnemyParts, true);
            SetCanShoot(vision.EnemyParts, true);
            vision.UpdateVisibleState(now);
        }

        [HarmonyPostfix]
        public static void Postfix(EnemyVisionClass __instance)
        {
            if (!_hookAnnounced)
            {
                _hookAnnounced = true;
                Plugin.LogSource.LogInfo("Hook active: SAIN TickEnemy is being patched");
            }

            Player enemyPlayer = EnemyPlayerRef(__instance);
            if (enemyPlayer == null || enemyPlayer.IsAI)
                return;                                   // only the human player matters

            float now = Time.time;
            float distance = Vector3.Distance(__instance.Player.Position, enemyPlayer.Position);
            if (distance > MaxDistance)
                return;                                   // too far: nothing to do, save CPU

            RollState state = States.GetOrCreateValue(__instance);

            // ── Inputs ──
            bool inViewCone  = __instance.Angles.CanBeSeen;
            bool lineOfSight = __instance.EnemyParts.LineOfSight;  // SAIN's ray (bushes block it too)
            bool vision      = __instance.EnemyParts.CanBeSeen;

            // ── Our own foliage check (only needed when SAIN can't see you; max 4x/s) ──
            if (vision)
            {
                state.LastCheckFoliageOnly = false;       // SAIN sees you anyway: not a foliage case
                state.LastBlocker = "";
            }
            else if (now - state.LastCheckTime >= FoliageCheckInterval)
            {
                state.LastCheckTime = now;
                state.LastCheckFoliageOnly = CheckFoliageOnly(__instance, out string blocker);
                state.LastBlocker = blocker;
            }
            bool foliageOnly = !vision && state.LastCheckFoliageOnly;

            // ── Latch reset (off-delay) ──
            if (foliageOnly)
            {
                state.LastFoliageTime = now;
            }
            else if (state.Spotted && now - state.LastFoliageTime > ForgetDelay)
            {
                state.Spotted = false;
                Plugin.LogSource.LogInfo($"Lost you at {distance:0.0} m: latch reset (visible={vision}, blockedBy={state.LastBlocker})");
            }

            // ── Latch set: roll only when the bot is actually looking your way ──
            if (foliageOnly && inViewCone && !state.Spotted && now - state.LastRollTime >= RollInterval)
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

            // ── Diagnostic ──
            if (DiagnosticLog && now - state.LastDiagTime >= 1f)
            {
                state.LastDiagTime = now;
                string botName = __instance.Player?.Profile?.Nickname ?? "?";
                Plugin.LogSource.LogInfo(
                    $"[Diag] {botName} -> you at {distance:0.0} m: " +
                    $"inViewCone={inViewCone}, sainLoS={lineOfSight}, sainVision={vision}, " +
                    $"foliageOnly={foliageOnly}, blockedBy={state.LastBlocker}, spotted={state.Spotted}, " +
                    $"sainVisible={__instance.IsVisible}, canShoot={__instance.EnemyParts.CanShoot}");
            }
        }

        // Straight line: 100% at MinDistance or closer, 0% at MaxDistance or farther.
        public static float CalculateChance(float distance, float minDistance, float maxDistance)
        {
            if (distance < minDistance)
                return 1f;
            if (distance > maxDistance)
                return 0f;
            float fraction = (distance - minDistance) / (maxDistance - minDistance);
            return 1f - fraction;
        }
    }
}
