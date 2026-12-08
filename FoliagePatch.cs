using EFT;
using HarmonyLib;
using SAIN;
using SAIN.Components;
using SAIN.Models.Enums;
using SAIN.SAINComponent.Classes.EnemyClasses;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace tijlovichy.FoliageVision
{
    // ─────────────────────────────────────────────────────────────────────────
    // How SAIN's vision works (the parts we care about):
    //
    //  1. VisionRaycastJob (~30x/s) fires 3 rays per body part: LineOfSight, Vision, Shoot.
    //     Each result goes into EnemyPartDataClass.SetLineOfSight(...).
    //     A ray is a SUCCESS only when hit.collider == null (nothing in the way).
    //  2. EnemyVisionClass.TickEnemy (every frame) recomputes LineOfSight / CanBeSeen / CanShoot
    //     from "was there a successful ray in the last 0.25 s?". Anything we write into
    //     those flags ourselves is simply overwritten on the next frame.
    //  3. EFT's own look code only runs when SAIN says CanBeSeen, and then ramps up
    //     EnemyInfo.IsVisible over time. Aiming uses the point of the last SUCCESSFUL Shoot ray.
    //
    // So instead of overwriting SAIN's OUTPUTS (v4), v5 changes SAIN's INPUT:
    //  - RaycastPatch (prefix on SetLineOfSight): if the ray was blocked ONLY by foliage,
    //    remember that ("hidden by foliage"), and if this bot has spotted you, hand SAIN an
    //    empty hit instead. SAIN then thinks the ray was clear, and everything downstream
    //    (flags, EFT visibility, shoot point, timing) works the normal SAIN way.
    //  - LatchPatch (postfix on TickEnemy): the dice roll / latch logic, once per bot-enemy pair.
    //  - EftLineOfSightPatch (on EFT's EnemyPartVision.CheckLineOfSight): EFT has its own foliage
    //    penalty behind SAIN's. Once spotted, we undo it too (see that class).
    //
    // PLC analogy:
    //  - RaycastPatch is the input card: it conditions the raw sensor signal.
    //  - LatchPatch is your rung: SET/RESET latch with timers.
    //  - RollState is the instance data block, one per bot/enemy pair.
    // ─────────────────────────────────────────────────────────────────────────

    internal class RollState
    {
        public bool InRange;                     // written by the latch, read by the raycast patch
        public bool Spotted;                     // the latch
        public float LastRollTime = -999f;
        public float LastFoliageTime = -999f;    // last time a ray was blocked ONLY by foliage
        public float LastDiagTime = -999f;
        public string LastFoliageName = "";      // what foliage blocked (diag)
        public string LastBlocker = "";          // what solid thing blocked (diag)

        // What EFT's own vision said in its last CheckLineOfSight, BEFORE we override it (diag)
        public bool EftLineOfSight;
        public float EftSpeedRatio = 1f;         // speed after EFT's obstacle check / speed before (1 = no slowdown)
        public float EftPenetration;             // how deep EFT thinks its ray went through obstacles
        public bool EftIsGreen;                  // EFT's own "looking through foliage" flag
    }

    internal static class FoliageVisionCore
    {
        // ── Tuning (hard-coded for now; later these become F12 config entries) ──
        public const float MinDistance = 10f;      // closer than this: 100% chance
        public const float MaxDistance = 50f;      // farther than this: 0% chance (and no checks at all)
        public const float RollInterval = 1f;      // seconds between dice rolls while not yet spotted
        public const float ForgetDelay = 2f;       // seconds out of "hidden by foliage" before the latch resets
        public const float FoliageMemory = 0.5f;   // a foliage-only hit counts as "hidden" for this long

        // Diagnostic logging: once per second per bot within MaxDistance. Set to false once it works.
        public const bool DiagnosticLog = true;

        // Object / layer names that count as see-through foliage (lower case, "contains" match).
        // Tree trunks, rocks, walls etc. are NOT in this list, so they still block.
        // If the diag log shows a bush that blocks you ("blockedBy=..."), add a piece of its name here.
        private static readonly string[] FoliageNames =
        {
            "bush", "filbert", "fibert", "plant", "grass", "fern", "shrub", "leaves", "foliage", "hedge"
        };

        // bot/enemy pair -> state, and body part -> the same state (so the raycast patch can find it).
        public static readonly ConditionalWeakTable<EnemyVisionClass, RollState> States =
            new ConditionalWeakTable<EnemyVisionClass, RollState>();
        public static readonly ConditionalWeakTable<EnemyPartDataClass, RollState> PartStates =
            new ConditionalWeakTable<EnemyPartDataClass, RollState>();

        public static RollState GetState(EnemyVisionClass vision) => States.GetValue(vision, CreateState);

        private static RollState CreateState(EnemyVisionClass vision)
        {
            var state = new RollState();
            foreach (EnemyPartDataClass part in vision.EnemyParts.PartsArray)
            {
                PartStates.Remove(part);
                PartStates.Add(part, state);
            }
            return state;
        }

        // ── Foliage detection ──

        // Name checks allocate strings, and this runs a lot, so remember the answer per collider.
        private static readonly Dictionary<int, bool> FoliageCache = new Dictionary<int, bool>();
        private static readonly RaycastHit[] HitBuffer = new RaycastHit[16];

        public static bool IsFoliage(Collider collider)
        {
            int id = collider.GetInstanceID();
            if (FoliageCache.TryGetValue(id, out bool cached))
                return cached;

            if (FoliageCache.Count > 20000)
                FoliageCache.Clear();            // safety valve, e.g. after many raids

            bool result = NameIsFoliage(LayerMask.LayerToName(collider.gameObject.layer));
            Transform t = collider.transform;
            for (int level = 0; level < 3 && t != null && !result; level++, t = t.parent)
                result = NameIsFoliage(t.name);

            FoliageCache[id] = result;
            return result;
        }

        private static bool NameIsFoliage(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            name = name.ToLowerInvariant();
            foreach (string f in FoliageNames)
            {
                if (name.Contains(f))
                    return true;
            }
            return false;
        }

        public static string Describe(Collider collider) =>
            collider == null ? "" : $"{collider.name} [layer {LayerMask.LayerToName(collider.gameObject.layer)}]";

        // SAIN's ray only tells us the FIRST thing it hit. If that is foliage, cast a second ray
        // from just behind it to the target, with the same layers, and check everything else too.
        public static bool OnlyFoliageInTheWay(RaycastHit firstHit, Vector3 target, int mask, out string blocker)
        {
            blocker = "";
            if (!IsFoliage(firstHit.collider))
            {
                blocker = Describe(firstHit.collider);
                return false;
            }

            Vector3 toTarget = target - firstHit.point;
            float distance = toTarget.magnitude;
            if (distance < 0.1f)
                return true;

            Vector3 dir = toTarget / distance;
            Vector3 start = firstHit.point + dir * 0.01f;    // step 1 cm past the first hit
            int count = Physics.RaycastNonAlloc(start, dir, HitBuffer, distance - 0.06f, mask);
            for (int i = 0; i < count; i++)
            {
                Collider c = HitBuffer[i].collider;
                if (c != null && !IsFoliage(c))
                {
                    blocker = Describe(c);
                    return false;                // a wall / rock / trunk behind the bush
                }
            }
            return true;
        }

        // The same layers SAIN uses for each ray type (see SAIN VisionRaycastJob).
        public static int MaskFor(ERaycastCheck type)
        {
            switch (type)
            {
                case ERaycastCheck.Vision: return LayersMaskController.AI;
                case ERaycastCheck.Shoot: return LayersMaskController.HighPolyWithTerrainMaskAI;
                default: return LayersMaskController.HighPolyWithTerrainNoGrassMask;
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

    // ── Input card: condition SAIN's raw raycast results ──
    [HarmonyPatch(typeof(EnemyPartDataClass), nameof(EnemyPartDataClass.SetLineOfSight))]
    public static class RaycastPatch
    {
        [HarmonyPrefix]
        public static void Prefix(EnemyPartDataClass __instance, Vector3 castPoint, ref RaycastHit raycastHit,
            ERaycastCheck type, float time)
        {
            if (raycastHit.collider == null)
                return;                                  // ray was clear: SAIN sees this part anyway

            if (!FoliageVisionCore.PartStates.TryGetValue(__instance, out RollState state) || !state.InRange)
                return;                                  // not the human player, or too far away

            if (!FoliageVisionCore.OnlyFoliageInTheWay(raycastHit, castPoint, FoliageVisionCore.MaskFor(type),
                    out string blocker))
            {
                if (type != ERaycastCheck.Shoot)
                    state.LastBlocker = blocker;
                return;                                  // something solid blocks: leave it to SAIN
            }

            if (type != ERaycastCheck.Shoot)             // only the eye rays decide "hidden by foliage"
            {
                state.LastFoliageTime = time;
                state.LastFoliageName = raycastHit.collider.name;
            }

            if (state.Spotted)
                raycastHit = default;                    // the bush becomes glass: SAIN counts a success
        }
    }

    // ── The rung: dice roll + latch, once per bot/enemy pair per frame ──
    [HarmonyPatch(typeof(EnemyVisionClass), nameof(EnemyVisionClass.TickEnemy))]
    public static class LatchPatch
    {
        private static readonly AccessTools.FieldRef<EnemyBase, Player> EnemyPlayerRef =
            AccessTools.FieldRefAccess<EnemyBase, Player>("<EnemyPlayer>k__BackingField");

        private static bool _hookAnnounced;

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
                return;                                  // only the human player matters

            RollState state = FoliageVisionCore.GetState(__instance);
            float now = Time.time;
            float distance = Vector3.Distance(__instance.Player.Position, enemyPlayer.Position);

            state.InRange = distance <= FoliageVisionCore.MaxDistance;
            if (!state.InRange)
            {
                if (state.Spotted)
                {
                    state.Spotted = false;               // don't keep seeing through bushes from far away
                    Plugin.LogSource.LogInfo($"Out of range at {distance:0.0} m: latch reset");
                }
                return;
            }

            // ── Inputs ──
            bool inViewCone = __instance.Angles.CanBeSeen;
            bool hiddenByFoliage = now - state.LastFoliageTime <= FoliageVisionCore.FoliageMemory;

            // ── Latch reset (off-delay timer) ──
            if (state.Spotted && now - state.LastFoliageTime > FoliageVisionCore.ForgetDelay)
            {
                state.Spotted = false;
                Plugin.LogSource.LogInfo($"Not in foliage for {FoliageVisionCore.ForgetDelay} s at {distance:0.0} m: latch reset");
            }

            // ── Latch set: roll only when the bot is actually looking your way ──
            if (hiddenByFoliage && inViewCone && !state.Spotted && now - state.LastRollTime >= FoliageVisionCore.RollInterval)
            {
                state.LastRollTime = now;
                float chance = FoliageVisionCore.CalculateChance(distance, FoliageVisionCore.MinDistance, FoliageVisionCore.MaxDistance);
                state.Spotted = Random.value < chance;
                Plugin.LogSource.LogInfo($"Roll at {distance:0.0} m: chance {chance:0.00}, spotted: {state.Spotted}");
            }

            // ── Diagnostic ──
            if (FoliageVisionCore.DiagnosticLog && now - state.LastDiagTime >= 1f)
            {
                state.LastDiagTime = now;
                string botName = __instance.Player?.Profile?.Nickname ?? "?";
                Plugin.LogSource.LogInfo(
                    $"[Diag] {botName} -> you at {distance:0.0} m: " +
                    $"inViewCone={inViewCone}, hiddenByFoliage={hiddenByFoliage} ({state.LastFoliageName}), " +
                    $"spotted={state.Spotted}, sainLoS={__instance.EnemyParts.LineOfSight}, " +
                    $"sainCanBeSeen={__instance.EnemyParts.CanBeSeen}, canShoot={__instance.EnemyParts.CanShoot}, " +
                    $"isVisible={__instance.IsVisible}, lastSolidBlocker={state.LastBlocker} | " +
                    $"EFT: los={state.EftLineOfSight}, speed x{state.EftSpeedRatio:0.00}, " +
                    $"penetration={state.EftPenetration:0.00}, green={state.EftIsGreen}");
            }
        }
    }

    // ── Second input card: EFT's own vision ──
    //
    // SAIN only decides WHETHER EFT may look (CanBeSeen). EFT itself then runs
    // EnemyPartVision.CheckLineOfSight, which has its OWN foliage system ("green" obstacles):
    // a bush lowers visibilityChangeSpeedK (how fast the bot "fills up" seeing you) and can
    // clear HasLineOfSight. EnemyInfo.IsVisible only turns true when that fills up.
    // That is why a bot that saw you before you entered the bush kept shooting
    // (its visibility was already full), but a bot that never saw you could not get there.
    //
    // Fix: once our latch says "spotted" and SAIN agrees it can see you, undo EFT's foliage penalty.
    //
    // EFT's types are looked up by name (AccessTools) instead of written in the code,
    // because their private fields are not reachable from a normal compile.
    [HarmonyPatch]
    public static class EftLineOfSightPatch
    {
        private static System.Type _partVisionType;
        private static AccessTools.FieldRef<object, bool> HasLineOfSight;
        private static AccessTools.FieldRef<object, float> PenetrationDepth;
        private static AccessTools.FieldRef<object, bool> IsGreen;
        private static AccessTools.FieldRef<object, IPlayer> PartEnemyPlayer;

        // Harmony calls Prepare() first: returning false skips this patch instead of crashing the mod.
        public static bool Prepare()
        {
            if (HasLineOfSight != null)
                return true;
            try
            {
                _partVisionType = AccessTools.TypeByName("EnemyPartVision");
                System.Type partType = AccessTools.TypeByName("EnemyPart");
                HasLineOfSight = AccessTools.FieldRefAccess<bool>(_partVisionType, "_hasLineOfSight");
                PenetrationDepth = AccessTools.FieldRefAccess<float>(_partVisionType, "_obstaclePenetrationDepth");
                IsGreen = AccessTools.FieldRefAccess<bool>(_partVisionType, "_isGreen");
                PartEnemyPlayer = AccessTools.FieldRefAccess<IPlayer>(partType, "<EnemyPlayer>k__BackingField");
                return true;
            }
            catch (System.Exception e)
            {
                Plugin.LogSource.LogError($"EFT vision patch disabled, could not find EFT members: {e.Message}");
                return false;
            }
        }

        public static MethodBase TargetMethod() => AccessTools.Method(_partVisionType, "CheckLineOfSight");

        // Remember the speed before EFT's obstacle check touches it.
        [HarmonyPrefix]
        public static void Prefix(ref float visibilityChangeSpeedK, out float __state)
        {
            __state = visibilityChangeSpeedK;
        }

        // Postfixes also run when SAIN's prefix skipped the original method, so check SAIN's gate ourselves.
        [HarmonyPostfix]
        public static void Postfix(object __instance, BotOwner owner, object part, ref float visibilityChangeSpeedK, float __state)
        {
            IPlayer enemyPlayer = PartEnemyPlayer(part);
            if (owner == null || enemyPlayer == null || enemyPlayer.IsAI)
                return;
            if (!SAINEnableClass.GetSAIN(owner.ProfileId, out BotComponent bot))
                return;
            Enemy enemy = bot.EnemyController?.GetEnemy(enemyPlayer.ProfileId, false);
            if (enemy == null || !FoliageVisionCore.States.TryGetValue(enemy.Vision, out RollState state))
                return;

            // Diagnostic: what EFT decided on its own
            state.EftLineOfSight = HasLineOfSight(__instance);
            state.EftSpeedRatio = __state > 0f ? visibilityChangeSpeedK / __state : 1f;
            state.EftPenetration = PenetrationDepth(__instance);
            state.EftIsGreen = IsGreen(__instance);

            if (!state.Spotted || !state.InRange)
                return;                                   // not spotted: EFT's normal foliage rules apply
            if (!enemy.Vision.Angles.CanBeSeen || !enemy.Vision.EnemyParts.CanBeSeen)
                return;                                   // SAIN says no (looking away / solid cover)

            HasLineOfSight(__instance) = true;
            PenetrationDepth(__instance) = 0f;
            if (visibilityChangeSpeedK < __state)
                visibilityChangeSpeedK = __state;         // remove the foliage slowdown, keep SAIN's own modifiers
        }
    }
}
