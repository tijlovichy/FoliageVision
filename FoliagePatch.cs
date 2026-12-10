using EFT;
using HarmonyLib;
using SAIN;
using SAIN.Components;
using SAIN.Models.Enums;
using SAIN.SAINComponent.Classes.EnemyClasses;
using SAIN.SAINComponent.SubComponents.CoverFinder;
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
    //     from "was there a successful ray in the last 0.25 s?".
    //  3. EFT's own look code only runs when SAIN says CanBeSeen, and then ramps up
    //     EnemyInfo.IsVisible over time. Aiming uses the point of the last SUCCESSFUL Shoot ray.
    //
    // Our patches:
    //  - RaycastPatch (prefix on SetLineOfSight): if the ray was blocked ONLY by foliage, remember
    //    that and how thick the foliage is. If this bot has spotted you, hand SAIN an empty hit,
    //    so SAIN thinks the ray was clear.
    //  - LatchPatch (postfix on TickEnemy): the suspicion meter (see SuspicionMeter.cs) and the latch.
    //  - EftLineOfSightPatch (on EFT's EnemyPartVision.CheckLineOfSight): EFT has its own foliage
    //    penalty behind SAIN's. Once spotted, we undo it too.
    //  - ShotPatch (on Player.OnMakingShot): counts your shots, for the shooting bonus.
    //  - AimScatterPatch (on EFT's BotAimingData.UpdateEndTargetPoint): worse aim through thick foliage.
    //  - CoverPriorityPatch (on SAIN's SainBotCoverData.HandleLists): bots check solid cover before bushes.
    //  - TreeCoverCheckPatch (on SAIN's CoverAnalyzer.CheckLineOfSightToTarget): tree trunks are tested at body height.
    //  - CoverStatsPatch (on SAIN's CoverAnalyzer.CheckCreateNewCoverPoint): diagnostic counts of accepted/refused cover.
    //
    // PLC analogy:
    //  - RaycastPatch is the input card: it conditions the raw sensor signal.
    //  - LatchPatch is your rung: an integrator (the meter) driving a SET/RESET latch with timers.
    //  - BotEnemyState is the instance data block, one per bot/enemy pair.
    // ─────────────────────────────────────────────────────────────────────────

    internal class BotEnemyState
    {
        public bool InRange;                     // written by the latch, read by the raycast patch
        public bool InViewCone;                  // written by the latch: is the bot looking your way?
        public float LastMeasureTime = -999f;    // last time RaycastPatch measured an eye ray (before spotted)
        public bool Spotted;                     // the latch
        public float Suspicion;                  // the meter, 0..1
        public float LastTickTime = -1f;
        public float LastFoliageTime = -999f;    // last time an eye ray was blocked ONLY by foliage
        public float LastSeenTime = -999f;       // last time the bot actually saw you (EFT's IsVisible)
        public float SpottedTime = -999f;        // when the latch was last set
        public float MemoryUntil = -999f;        // until then the bot remembers you: the meter can't drain below half
        public int SpotCount;                    // times the latch was set while the bot remembered you (0 once it forgets)
        public float FoliageThickness;           // metres of foliage, smoothed over recent rays
        public int ShotsSeen = -1;               // your shot counter at the last check (-1 = not synced yet)

        public bool HasLastPosition;
        public Vector3 LastEnemyPosition;
        public float EnemySpeed;                 // m/s, smoothed

        // Diagnostics
        public float LastDiagTime = -999f;
        public string LastFoliageName = "";
        public string LastBlocker = "";
        public string ThicknessBreakdown = "";   // which bushes the last measured eye ray went through
        public string RustleBush;                // the bush you rustled in this tick (null = not rustling)
        public float RustleRateNow;
        public float Rate, DistanceF, ThicknessF, StanceF, MovementF, LightF, RepeatF;

        // What EFT's own vision said in its last CheckLineOfSight, BEFORE we override it
        public bool EftLineOfSight;
        public float EftSpeedRatio = 1f;
        public float EftPenetration;
        public bool EftIsGreen;

        // SAIN's gate this frame (view cone AND a clear ray), written by LatchPatch for the EFT patch
        public bool SainCanSee;

        // Aim scatter through thick foliage (AimScatterPatch)
        public Vector3 ScatterDirection;          // random point in a unit sphere, re-rolled every ScatterInterval
        public float NextScatterTime = -999f;
        public float ScatterRadius;               // metres, set by LatchPatch each tick, used by AimScatterPatch
    }

    internal static class FoliageVisionCore
    {
        // ── Tuning: read live from the F12 settings (Settings.cs) ──
        public static bool Enabled => Settings.Enabled.Value;
        public static float MinDistance => Settings.MinDistance.Value;       // closest distance band for the meter
        public static float MaxDistance => Settings.MaxDistance.Value;       // farther than this: no foliage spotting at all
        public static float ForgetDelay => Settings.ForgetDelay.Value;       // seconds without seeing you before the latch resets
        public static float AcquireGrace => Settings.AcquireGrace.Value;     // after the meter fills, EFT gets this long to turn IsVisible on
        public static float FoliageMemory => Settings.FoliageMemory.Value;   // a foliage-only hit counts as "hidden" for this long
        public static float MaxSeeThrough => Settings.MaxSeeThrough.Value;   // metres of foliage; thicker = no one sees through

        // Before a bot has spotted you, measure at most one of its eye rays per this many seconds (see RaycastPatch).
        public const float MeasureInterval = 0.1f;

        // Aim scatter: behind more than ScatterStart m of foliage a spotted bot's aim point wanders,
        // growing linearly to MaxScatter m at MaxSeeThrough (it can't see you exactly where you are).
        public static float ScatterStart => Settings.ScatterStart.Value;
        public static float MaxScatter => Settings.MaxScatter.Value;
        public static float ScatterInterval => Settings.ScatterInterval.Value;

        // Diagnostic logging: once per second per bot within MaxDistance.
        public static bool DiagnosticLog => Settings.DiagnosticLog.Value;

        // Last time any bot had an active aim scatter. AimScatterPatch runs for every aiming bot every
        // frame; this lets it stop at once when no bot is scattering at you (almost always).
        public static float LastScatterTime = -999f;

        // bot/enemy pair -> state, and body part -> the same state (so the raycast patch can find it).
        public static readonly ConditionalWeakTable<EnemyVisionClass, BotEnemyState> States =
            new ConditionalWeakTable<EnemyVisionClass, BotEnemyState>();
        public static readonly ConditionalWeakTable<EnemyPartDataClass, BotEnemyState> PartStates =
            new ConditionalWeakTable<EnemyPartDataClass, BotEnemyState>();

        public static BotEnemyState GetState(EnemyVisionClass vision) => States.GetValue(vision, CreateState);

        private static BotEnemyState CreateState(EnemyVisionClass vision)
        {
            var state = new BotEnemyState();
            foreach (EnemyPartDataClass part in vision.EnemyParts.PartsArray)
            {
                PartStates.Remove(part);
                PartStates.Add(part, state);
            }
            return state;
        }

        // Aim error radius (metres at the player) for this much foliage: 0 up to ScatterStart, MaxScatter at MaxSeeThrough.
        public static float ScatterRadius(float thickness) =>
            MaxScatter * Mathf.InverseLerp(ScatterStart, MaxSeeThrough, thickness);   // InverseLerp clamps 0..1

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

            if (!FoliageVisionCore.PartStates.TryGetValue(__instance, out BotEnemyState state) || !state.InRange)
                return;                                  // not the human player, or too far away

            bool shootRay = type == ERaycastCheck.Shoot;
            if (!state.Spotted)
            {
                if (shootRay)
                    return;                              // Shoot rays only matter once spotted (to aim through the bush)
                // Before the bot has spotted you, the eye rays only feed the meter. That needs no extra raycasts:
                //  - while the bot looks away (the meter can't fill then anyway; rustling needs no rays), and
                //  - more often than MeasureInterval: SAIN fires ~30 rays/s per body part, the meter needs ~10/s.
                // Once spotted every ray is checked, because each one decides whether THAT body part is seen.
                if (!state.InViewCone || time - state.LastMeasureTime < FoliageVisionCore.MeasureInterval)
                    return;
                state.LastMeasureTime = time;
            }

            // Thickness is measured on the eye rays only (also once spotted, for the MaxSeeThrough cutoff);
            // Shoot rays reuse that value.
            if (!FoliageDetection.OnlyFoliageInTheWay(raycastHit, castPoint, FoliageVisionCore.MaskFor(type),
                    checkSolids: type == ERaycastCheck.Vision, measureThickness: !shootRay,
                    out string blocker, out float thickness))
            {
                if (!shootRay)
                    state.LastBlocker = blocker;
                return;                                  // something solid blocks: leave it to SAIN
            }

            if (!shootRay)                               // only the eye rays decide "hidden by foliage"
            {
                state.LastFoliageTime = time;
                state.LastFoliageName = raycastHit.collider.name;
                // Smooth: rays go to random points on random body parts, so single values jump around.
                state.FoliageThickness = Mathf.Lerp(state.FoliageThickness, thickness, 0.3f);
                if (FoliageVisionCore.DiagnosticLog)
                    state.ThicknessBreakdown = FoliageDetection.LastBreakdown;
            }

            if (state.Spotted && state.FoliageThickness <= FoliageVisionCore.MaxSeeThrough)
                raycastHit = default;                    // the bush becomes glass: SAIN counts a success
            // Thicker than MaxSeeThrough: the hit stays, SAIN loses sight and the latch resets after ForgetDelay.
        }
    }

    // ── Shot counter: Player.OnMakingShot runs for every shot any player fires ──
    internal class ShotRecord
    {
        public int Count;
    }

    [HarmonyPatch]
    public static class ShotPatch
    {
        private static readonly ConditionalWeakTable<Player, ShotRecord> Shots = new ConditionalWeakTable<Player, ShotRecord>();

        public static MethodBase TargetMethod() => AccessTools.Method(typeof(Player), "OnMakingShot");

        public static bool Prepare() => TargetMethod() != null;   // skip (don't crash) if EFT renamed it

        [HarmonyPostfix]
        public static void Postfix(Player __instance)
        {
            if (__instance != null && !__instance.IsAI)
                Shots.GetOrCreateValue(__instance).Count++;
        }

        public static int CountFor(Player player) => Shots.TryGetValue(player, out ShotRecord r) ? r.Count : 0;
    }

    // ── The rung: suspicion meter + latch, once per bot/enemy pair per frame ──
    [HarmonyPatch(typeof(EnemyVisionClass), nameof(EnemyVisionClass.TickEnemy))]
    public static class LatchPatch
    {
        private static readonly AccessTools.FieldRef<EnemyBase, Player> EnemyPlayerRef =
            AccessTools.FieldRefAccess<EnemyBase, Player>("<EnemyPlayer>k__BackingField");
        private static readonly AccessTools.FieldRef<EnemyBase, Enemy> EnemyRef =
            AccessTools.FieldRefAccess<EnemyBase, Enemy>("<Enemy>k__BackingField");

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
                return;                                  // only human players matter

            if (!FoliageVisionCore.Enabled)
            {
                // Switched off in F12: drop everything, so every other patch does nothing.
                if (FoliageVisionCore.States.TryGetValue(__instance, out BotEnemyState off))
                {
                    off.InRange = false;
                    off.Spotted = false;
                    off.Suspicion = 0f;
                    off.MemoryUntil = -999f;
                    off.SpotCount = 0;
                    off.ScatterRadius = 0f;
                }
                return;
            }

            BotEnemyState state = FoliageVisionCore.GetState(__instance);
            float now = Time.time;
            float dt = state.LastTickTime < 0f ? 0f : Mathf.Min(now - state.LastTickTime, 0.5f);
            state.LastTickTime = now;

            UpdateSpeed(state, enemyPlayer.Position, dt);

            float distance = Vector3.Distance(__instance.Player.Position, enemyPlayer.Position);
            string botName = __instance.Player?.Profile?.Nickname ?? "?";
            int shots = ShotPatch.CountFor(enemyPlayer);

            // Memory ran out: the bot has forgotten you, including how often it spotted you.
            if (!state.Spotted && state.SpotCount > 0 && now >= state.MemoryUntil)
                state.SpotCount = 0;

            state.InRange = distance <= FoliageVisionCore.MaxDistance;
            if (!state.InRange)
            {
                state.ShotsSeen = shots;                 // shots fired out of range must not count later
                if (state.Spotted)
                {
                    state.Spotted = false;               // don't keep seeing through bushes from far away
                    state.MemoryUntil = now + SuspicionMeter.MemoryTime;
                    Plugin.LogSource.LogInfo($"{botName}: out of range at {distance:0.0} m, latch reset, remembers you for {SuspicionMeter.MemoryTime:0} s");
                }
                state.Suspicion = SuspicionMeter.Floor(state, now);   // half while it remembers you, else empty
                state.ScatterRadius = 0f;
                return;
            }

            // ── Inputs ──
            Enemy enemy = EnemyRef(__instance);
            bool inViewCone = __instance.Angles.CanBeSeen;
            state.InViewCone = inViewCone;
            state.SainCanSee = inViewCone && __instance.EnemyParts.CanBeSeen;
            bool hiddenByFoliage = now - state.LastFoliageTime <= FoliageVisionCore.FoliageMemory;
            // Thickness is only measured while you are hidden, so outside foliage the value is stale: ignore it then.
            bool tooThick = hiddenByFoliage && state.FoliageThickness > FoliageVisionCore.MaxSeeThrough;
            // Can the bot notice you at all right now? Hidden in foliage it can see through, and looking your way.
            bool canNotice = hiddenByFoliage && inViewCone && !tooThick;

            // ── Tracking: a bot that already sees you (e.g. in the open) keeps you when you step into a bush. ──
            // Setting the latch here means RaycastPatch clears the foliage hits from the very first ray in the bush.
            if (__instance.IsVisible)
            {
                state.LastSeenTime = now;
                if (!state.Spotted)
                {
                    state.Spotted = true;
                    state.SpottedTime = now;
                    state.Suspicion = 1f;
                    state.SpotCount++;
                    Plugin.LogSource.LogInfo($"{botName} sees you at {distance:0.0} m: tracking you into foliage (spot #{state.SpotCount})");
                    ShareWithSquad(__instance, enemyPlayer, now, botName);
                }
            }

            // ── Latch reset (off-delay timer): the bot hasn't actually seen you for ForgetDelay s,
            // e.g. you went behind a wall or it looked away. While spotted, a bush is see-through,
            // so a bot that faces you through foliage keeps IsVisible true and keeps the latch.
            // The bot then remembers you for MemoryTime s: the meter holds at half instead of draining.
            // Not during the first AcquireGrace s after the meter filled: EFT only turns IsVisible on a
            // moment after the bush becomes see-through, so without this the latch reset at once. ──
            bool acquiring = now - state.SpottedTime < FoliageVisionCore.AcquireGrace;
            if (state.Spotted && !acquiring && now - state.LastSeenTime > FoliageVisionCore.ForgetDelay)
            {
                state.Spotted = false;
                state.Suspicion = SuspicionMeter.ResumeSuspicion;
                state.MemoryUntil = now + SuspicionMeter.MemoryTime;
                string why = tooThick ? $"foliage too thick ({state.FoliageThickness:0.0} m)" : $"lost sight of you for {FoliageVisionCore.ForgetDelay} s";
                Plugin.LogSource.LogInfo($"{botName}: {why} at {distance:0.0} m, latch reset, remembers you for {SuspicionMeter.MemoryTime:0} s");
            }

            // ── Rustling: moving through foliage makes noise. The bot hears it even when it looks away,
            // but noise alone only fills the meter up to RustleCap: it still has to SEE you to spot you. ──
            state.RustleBush = null;
            state.RustleRateNow = 0f;
            float rustleRange = Settings.RustleRange.Value;
            if (!state.Spotted && Settings.RustleRate.Value > 0f && distance <= rustleRange
                && state.EnemySpeed >= Settings.RustleSpeed.Value
                && FoliageDetection.InsideFoliage(enemyPlayer, out state.RustleBush))
            {
                // full rate up to MinDistance, fading to 0 at RustleRange (InverseLerp clamps 0..1)
                state.RustleRateNow = Settings.RustleRate.Value
                    * Mathf.InverseLerp(rustleRange, FoliageVisionCore.MinDistance, distance);
            }
            bool rustling = state.RustleBush != null;

            // ── Meter: fill while you are hidden in see-through foliage AND the bot looks your way, else drain.
            // Once spotted the meter is full, so the factors aren't worked out at all. ──
            state.Rate = 0f;
            if (canNotice && !state.Spotted)
            {
                state.DistanceF = SuspicionMeter.Distance(distance);
                state.ThicknessF = SuspicionMeter.Thickness(state.FoliageThickness);
                state.StanceF = SuspicionMeter.Stance(enemyPlayer);
                state.MovementF = SuspicionMeter.Movement(state.EnemySpeed);
                state.LightF = SuspicionMeter.Light(enemy, __instance.BotOwner);
                state.RepeatF = SuspicionMeter.Repeat(state);
                state.Rate = state.DistanceF * state.ThicknessF * state.StanceF * state.MovementF * state.LightF
                             * state.RepeatF / SuspicionMeter.BaseTimeToSpot;
                state.Suspicion += state.Rate * dt;
            }
            else if (!state.Spotted && !rustling)
            {
                // Drain, but not below half while the bot remembers you (after MemoryTime it drains to 0).
                float floor = SuspicionMeter.Floor(state, now);
                if (state.Suspicion > floor)
                    state.Suspicion = Mathf.Max(floor, state.Suspicion - dt / SuspicionMeter.DrainTime);
            }

            // Noise on top, never pushing the meter past RustleCap (and never lowering it).
            float rustleCap = Settings.RustleCap.Value;
            if (rustling && state.Suspicion < rustleCap)
                state.Suspicion = Mathf.Min(rustleCap, state.Suspicion + state.RustleRateNow * dt);

            // ── Shots: a one-time bump per shot the bot can see you fire from the foliage ──
            if (state.ShotsSeen >= 0 && shots > state.ShotsSeen && canNotice && !state.Spotted)
            {
                float bonus = SuspicionMeter.ShotBonusFor(enemy) * (shots - state.ShotsSeen);
                state.Suspicion += bonus;
                Plugin.LogSource.LogInfo($"{botName} saw you shoot from foliage at {distance:0.0} m: suspicion +{bonus:0.00}");
            }
            state.ShotsSeen = shots;

            state.Suspicion = Mathf.Clamp01(state.Suspicion);

            // ── Latch set ──
            if (!state.Spotted && state.Suspicion >= 1f)
            {
                state.Spotted = true;
                state.SpottedTime = now;
                state.SpotCount++;
                Plugin.LogSource.LogInfo($"{botName} spotted you in foliage at {distance:0.0} m (spot #{state.SpotCount})");
                ShareWithSquad(__instance, enemyPlayer, now, botName);
            }

            // ── Aim scatter amount for AimScatterPatch: only while spotted and you are hidden in foliage ──
            state.ScatterRadius = state.Spotted && hiddenByFoliage
                ? FoliageVisionCore.ScatterRadius(state.FoliageThickness)
                : 0f;
            if (state.ScatterRadius > 0f)
                FoliageVisionCore.LastScatterTime = now;

            // ── Diagnostic ──
            if (FoliageVisionCore.DiagnosticLog && now - state.LastDiagTime >= 1f)
            {
                state.LastDiagTime = now;
                string factors = state.Rate > 0f
                    ? $"+{state.Rate:0.00}/s [dist {state.DistanceF:0.00}, thick {state.ThicknessF:0.00}, " +
                      $"stance {state.StanceF:0.00}, move {state.MovementF:0.00} ({state.EnemySpeed:0.0} m/s), light {state.LightF:0.00}, repeat {state.RepeatF:0.00}]"
                    : state.Spotted ? "spotted"
                    : rustling ? "can't see you, only hears you"
                    : tooThick ? "not filling (foliage too thick)" : "not filling";
                if (hiddenByFoliage)
                    factors += $", foliage {state.FoliageThickness:0.0} m [{state.ThicknessBreakdown}]";
                if (rustling)
                    factors += $", rustling in {state.RustleBush} +{state.RustleRateNow:0.00}/s";
                if (state.SpotCount > 0)
                    factors += $", spots {state.SpotCount}";
                float memoryLeft = state.MemoryUntil - now;
                if (!state.Spotted && memoryLeft > 0f)
                    factors += $", remembers you {memoryLeft:0} s";
                if (state.Spotted && state.ScatterRadius > 0f)
                    factors += $", aim scatter {state.ScatterRadius:0.00} m";
                Plugin.LogSource.LogInfo(
                    $"[Diag] {botName} -> you at {distance:0.0} m: suspicion={state.Suspicion:0.00} {factors}, " +
                    $"inViewCone={inViewCone}, hiddenByFoliage={hiddenByFoliage} ({state.LastFoliageName}), spotted={state.Spotted}, " +
                    $"sainCanBeSeen={__instance.EnemyParts.CanBeSeen}, isVisible={__instance.IsVisible}, lastSolidBlocker={state.LastBlocker} | " +
                    $"EFT: los={state.EftLineOfSight}, speed x{state.EftSpeedRatio:0.00}, penetration={state.EftPenetration:0.00}, green={state.EftIsGreen}");
            }
        }

        // ── Squad: a bot that spots you calls it out. Squadmates within SquadShareRange start remembering
        // you, exactly as if they had lost you themselves: meter held at ResumeSuspicion for MemoryTime.
        // They don't count it as one of their own spots, and they don't pass it on further.
        // (PLC analogy: one station's alarm sets a "pre-alarm" bit in the neighbouring stations' data blocks.)
        private static void ShareWithSquad(EnemyVisionClass vision, Player enemyPlayer, float now, string botName)
        {
            if (!Settings.SquadShare.Value)
                return;
            BotComponent bot = vision.Bot;
            Dictionary<string, BotComponent> members = bot?.Squad?.Members;
            if (members == null || members.Count < 2)
                return;

            float range = Settings.SquadShareRange.Value;
            float memoryUntil = now + SuspicionMeter.MemoryTime;
            int told = 0;
            foreach (BotComponent member in members.Values)
            {
                if (member == null || member == bot || member.BotOwner == null || member.BotOwner.IsDead)
                    continue;
                if ((member.Position - bot.Position).sqrMagnitude > range * range)
                    continue;
                Enemy enemy = member.EnemyController?.GetEnemy(enemyPlayer.ProfileId, false);
                if (enemy == null)
                    continue;                                 // this squadmate doesn't know about you at all yet
                BotEnemyState other = FoliageVisionCore.GetState(enemy.Vision);
                if (other.Spotted)
                    continue;
                other.MemoryUntil = Mathf.Max(other.MemoryUntil, memoryUntil);
                other.Suspicion = Mathf.Max(other.Suspicion, SuspicionMeter.ResumeSuspicion);
                told++;
            }
            if (told > 0)
                Plugin.LogSource.LogInfo($"{botName} told {told} squadmate(s) about you: they remember you for {SuspicionMeter.MemoryTime:0} s");
        }

        // Our own speedometer: distance moved / time, smoothed so single-frame jitter doesn't matter.
        private static void UpdateSpeed(BotEnemyState state, Vector3 position, float dt)
        {
            if (state.HasLastPosition && dt > 0f)
            {
                float instant = Mathf.Min((position - state.LastEnemyPosition).magnitude / dt, 10f);
                state.EnemySpeed = Mathf.Lerp(state.EnemySpeed, instant, Mathf.Clamp01(dt * 5f));
            }
            state.LastEnemyPosition = position;
            state.HasLastPosition = true;
        }
    }

    // ── Aim scatter: the more foliage between bot and player, the worse a spotted bot aims ──
    //
    // EFT's BotAimingData.UpdateEndTargetPoint turns the point the bot WANTS to hit (RealTargetPoint)
    // into the point it actually aims at (EndTargetPoint = target + aim error). SAIN replaces that method
    // with its own prefix; a Harmony postfix still runs after it, so we add our error on top of SAIN's.
    //
    // The error is a random point in a sphere around you, re-rolled every ScatterInterval s, so the aim
    // jumps from spot to spot like a bot guessing where in the bush you are, instead of shaking every frame.
    // Only while the bot has spotted you, you are hidden in foliage, and that foliage is thicker than ScatterStart.
    //
    // PLC analogy: a noise generator added to the setpoint, with its amplitude scaled by the thickness signal.
    [HarmonyPatch]
    public static class AimScatterPatch
    {
        private static System.Type _aimingType;
        private static AccessTools.FieldRef<object, BotOwner> Owner;
        private static AccessTools.FieldRef<object, Vector3> EndTargetPoint;

        public static bool Prepare()
        {
            if (Owner != null)
                return true;
            try
            {
                _aimingType = AccessTools.TypeByName("BotAimingData");
                Owner = AccessTools.FieldRefAccess<BotOwner>(_aimingType, "_owner");
                EndTargetPoint = AccessTools.FieldRefAccess<Vector3>(_aimingType, "_endTargetPoint");
                if (TargetMethod() == null)
                    throw new System.MissingMethodException("BotAimingData.UpdateEndTargetPoint");
                return true;
            }
            catch (System.Exception e)
            {
                Plugin.LogSource.LogError($"Aim scatter disabled, could not find EFT members: {e.Message}");
                return false;
            }
        }

        public static MethodBase TargetMethod() => AccessTools.Method(_aimingType, "UpdateEndTargetPoint");

        [HarmonyPostfix]
        public static void Postfix(object __instance)
        {
            float now = Time.time;
            if (now - FoliageVisionCore.LastScatterTime > 0.5f)
                return;                                   // no bot is scattering at anyone: skip the lookups

            BotOwner owner = Owner(__instance);
            if (owner == null || !SAINEnableClass.GetSAIN(owner.ProfileId, out BotComponent bot))
                return;
            Enemy enemy = bot.GoalEnemy;                  // who the bot is aiming at
            if (enemy == null || enemy.IsAI || !FoliageVisionCore.States.TryGetValue(enemy.Vision, out BotEnemyState state))
                return;
            // LatchPatch works out the radius each tick; if it stopped ticking this pair, the value is stale.
            if (state.ScatterRadius <= 0f || now - state.LastTickTime > 0.5f)
                return;

            if (now >= state.NextScatterTime)
            {
                state.ScatterDirection = Random.insideUnitSphere;
                state.NextScatterTime = now + FoliageVisionCore.ScatterInterval;
            }
            EndTargetPoint(__instance) += state.ScatterDirection * state.ScatterRadius;
        }
    }

    // ── Cover priority: don't pick a shrub as cover when something solid is close ──
    //
    // SAIN's cover finder collects colliders in a 35 m box around the bot, sorts them by distance and
    // turns the first ones that work into cover points (at most 5 per pass). Nothing in it checks whether
    // a collider stops bullets, so the nearest bush often wins. After SAIN's sort we sort again, with every
    // foliage collider counted as FoliageCoverPenalty m farther away. Solid objects get checked first;
    // a bush is only used when not enough solid cover is close.
    //
    // HandleLists (not the tiny sort method itself) is patched, because the JIT may inline very small
    // methods, and a patch on an inlined method silently does nothing.
    //
    // PLC analogy: a priority sort on a request queue, with a fixed offset added to the low-priority requests.
    [HarmonyPatch(typeof(SainBotCoverData), nameof(SainBotCoverData.HandleLists))]
    public static class CoverPriorityPatch
    {
        // Reused buffers: this runs ~10x per second per bot in combat, so no new arrays each time.
        private static SainBotColliderData[] _items = new SainBotColliderData[128];
        private static float[] _keys = new float[128];
        private static float _nextLogTime;

        [HarmonyPostfix]
        public static void Postfix(SainBotCoverData __instance)
        {
            if (!Settings.Enabled.Value || !Settings.CoverPriority.Value)
                return;
            List<SainBotColliderData> list = __instance.ValidCollidersList;
            int n = list.Count;
            if (n < 2)
                return;
            if (_items.Length < n)
            {
                _items = new SainBotColliderData[n * 2];
                _keys = new float[n * 2];
            }

            float penalty = Settings.FoliageCoverPenalty.Value;
            int foliage = 0;
            for (int i = 0; i < n; i++)
            {
                SainBotColliderData data = list[i];
                float key = data.SqrMagnitude;            // SAIN's own sort key: squared distance
                if (data.Collider != null && FoliageDetection.IsBushForCover(data.Collider))
                {
                    float d = Mathf.Sqrt(key) + penalty;
                    key = d * d;
                    foliage++;
                }
                _items[i] = data;
                _keys[i] = key;
            }

            if (foliage > 0)
            {
                System.Array.Sort(_keys, _items, 0, n);   // sorts _items by _keys
                for (int i = 0; i < n; i++)
                    list[i] = _items[i];
            }
            System.Array.Clear(_items, 0, n);             // don't keep colliders alive through the static array

            if (FoliageVisionCore.DiagnosticLog && Time.time >= _nextLogTime)
            {
                // The first few colliders are the ones SAIN checks first: these become its cover points.
                _nextLogTime = Time.time + 5f;
                var first = new System.Text.StringBuilder();
                for (int i = 0; i < n && i < 5; i++)
                {
                    SainBotColliderData data = list[i];
                    bool bush = data.Collider != null && FoliageDetection.IsBushForCover(data.Collider);
                    first.Append(i == 0 ? "" : " | ")
                         .Append(FoliageDetection.DescribeWithParents(data.Collider))
                         .Append(' ').Append(Mathf.Sqrt(data.SqrMagnitude).ToString("0"))
                         .Append(bush ? " m (bush)" : " m");
                }
                Plugin.LogSource.LogInfo($"[Cover] {foliage} of {n} cover colliders are bushes (ranked {penalty:0} m farther away). Checked first: {first}");
                Plugin.LogSource.LogInfo($"[Cover] last 5 s: {CoverStats.Report()}");
                CoverStats.Reset();
            }
        }
    }

    // ── Diagnostics: which candidates SAIN accepted as cover, and why it refused the solid ones ──
    // Only counts while the diagnostic log is on. CoverPriorityPatch prints and resets it every 5 s.
    internal static class CoverStats
    {
        public static int SolidOk, SolidFail, BushOk, BushFail;
        public static readonly Dictionary<string, int> SolidReasons = new Dictionary<string, int>();

        public static void Reset()
        {
            SolidOk = SolidFail = BushOk = BushFail = 0;
            SolidReasons.Clear();
        }

        public static string Report()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append($"accepted {SolidOk} solid + {BushOk} bush, refused {SolidFail} solid + {BushFail} bush");
            if (SolidReasons.Count > 0)
            {
                sb.Append(". Solid refused because:");
                foreach (var pair in SolidReasons)
                    sb.Append(' ').Append(pair.Key).Append(' ').Append(pair.Value);
            }
            return sb.ToString();
        }
    }

    [HarmonyPatch(typeof(CoverAnalyzer), nameof(CoverAnalyzer.CheckCreateNewCoverPoint))]
    public static class CoverStatsPatch
    {
        [HarmonyPostfix]
        public static void Postfix(Collider collider, bool __result, ref string reason)
        {
            if (!FoliageVisionCore.DiagnosticLog || collider == null)
                return;
            bool bush = FoliageDetection.IsBushForCover(collider);
            if (__result)
            {
                if (bush) CoverStats.BushOk++; else CoverStats.SolidOk++;
                return;
            }
            if (bush)
            {
                CoverStats.BushFail++;
                return;
            }
            CoverStats.SolidFail++;
            string key = string.IsNullOrEmpty(reason) ? "unknown" : reason;
            CoverStats.SolidReasons.TryGetValue(key, out int count);
            CoverStats.SolidReasons[key] = count + 1;
        }
    }

    // ── Tree trunks: check cover at body height, not at the top of the tree ──
    //
    // Before SAIN accepts a cover point it fires 5 rays from the point toward you, and every ray must hit
    // the cover object. It fires them at the TOP of the object's bounding box (height minus 0.25 m), and
    // only 3 m far. For a bush or a wall that is about head height. For a 15-20 m tree it is the thin tip
    // of the trunk, high in the air: the rays miss, the tree is refused, and the bot falls back to the
    // next candidate, often a bush. So our sort put trees first, but SAIN then threw them out.
    //
    // For solid colliders taller than a standing bot we run the same 5-ray test at 1.5 m, where the bot's
    // body actually is. A thin pole still fails (the rays scatter 0.25 m sideways), a thick trunk passes.
    // Bushes and short cover keep SAIN's own test.
    //
    // PLC analogy: the presence sensor was mounted at the top of the machine guard instead of at the
    // height of the part; we move the sensor, not the logic.
    [HarmonyPatch]
    public static class TreeCoverCheckPatch
    {
        private const float CheckHeight = 1.5f;     // centre of the rays above the cover point (standing chest/head)
        private const float SphereRadius = 0.25f;   // same random scatter as SAIN

        public static bool Prepare()
        {
            if (TargetMethod() != null)
                return true;
            Plugin.LogSource.LogWarning("Tree cover patch disabled: SAIN's CoverAnalyzer.CheckLineOfSightToTarget not found");
            return false;
        }

        public static MethodBase TargetMethod() =>
            AccessTools.Method(typeof(CoverAnalyzer), "CheckLineOfSightToTarget");

        [HarmonyPrefix]
        public static bool Prefix(Vector3 position, Vector3 targetPosition, Collider collider, int maxIterations, ref bool __result)
        {
            if (!Settings.Enabled.Value || !Settings.CoverPriority.Value || collider == null)
                return true;                                   // run SAIN's own test
            Bounds bounds = collider.bounds;
            if (bounds.size.y <= CheckHeight + SphereRadius)
                return true;                                   // short cover: SAIN already tests at body height
            if (FoliageDetection.IsBushForCover(collider))
                return true;

            // The point may sit farther than SAIN's 3 m from the trunk when the collider is wide.
            Vector3 toCentre = bounds.center - position;
            toCentre.y = 0f;
            float maxDistance = Mathf.Max(3f, toCentre.magnitude + 1f);

            Vector3 raisedTarget = targetPosition + Vector3.up;
            for (int i = 0; i < maxIterations; i++)
            {
                Vector3 origin = position + Vector3.up * CheckHeight + Random.onUnitSphere * SphereRadius;
                Ray ray = new Ray(origin, raisedTarget - origin);
                if (!collider.Raycast(ray, out _, maxDistance))
                {
                    __result = false;                          // a ray got past: you could see the bot
                    return false;
                }
            }
            __result = true;
            return false;                                      // skip SAIN's test, use ours
        }
    }

    // ── Second input card: EFT's own vision ──
    //
    // SAIN only decides WHETHER EFT may look (CanBeSeen). EFT itself then runs
    // EnemyPartVision.CheckLineOfSight, which has its OWN foliage system ("green" obstacles):
    // a bush lowers visibilityChangeSpeedK (how fast the bot "fills up" seeing you) and can
    // clear HasLineOfSight. EnemyInfo.IsVisible only turns true when that fills up.
    // The log confirmed it: in a bush EFT reports green=True, speed x0.00, los=False.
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

        // EFT runs CheckLineOfSight per bot, per enemy, per body part, every frame. Looking the state up
        // through SAIN (bot by profile id, then enemy by profile id) each time is two dictionary lookups
        // with string keys; this remembers the answer per EnemyPartVision object instead.
        private static readonly ConditionalWeakTable<object, BotEnemyState> StateCache =
            new ConditionalWeakTable<object, BotEnemyState>();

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
                if (TargetMethod() == null)
                    throw new System.MissingMethodException("EnemyPartVision.CheckLineOfSight");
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
            if (owner == null || part == null)
                return;
            // A cached state is only trusted while LatchPatch still ticks it: if SAIN dropped and
            // re-added this enemy, it has a new state and the old one stops updating.
            if (StateCache.TryGetValue(__instance, out BotEnemyState state) && Time.time - state.LastTickTime > 1f)
            {
                StateCache.Remove(__instance);
                state = null;
            }
            if (state == null)
            {
                IPlayer enemyPlayer = PartEnemyPlayer(part);
                if (enemyPlayer == null || enemyPlayer.IsAI)
                    return;
                if (!SAINEnableClass.GetSAIN(owner.ProfileId, out BotComponent bot))
                    return;
                Enemy enemy = bot.EnemyController?.GetEnemy(enemyPlayer.ProfileId, false);
                if (enemy == null || !FoliageVisionCore.States.TryGetValue(enemy.Vision, out state))
                    return;                               // not set up yet: try again next frame
                StateCache.Add(__instance, state);
            }

            // Diagnostic: what EFT decided on its own
            state.EftLineOfSight = HasLineOfSight(__instance);
            state.EftSpeedRatio = __state > 0f ? visibilityChangeSpeedK / __state : 1f;
            state.EftPenetration = PenetrationDepth(__instance);
            state.EftIsGreen = IsGreen(__instance);

            if (!state.Spotted || !state.InRange)
                return;                                   // not spotted: EFT's normal foliage rules apply
            if (!state.SainCanSee)
                return;                                   // SAIN says no (looking away / solid cover)

            HasLineOfSight(__instance) = true;
            PenetrationDepth(__instance) = 0f;
            if (visibilityChangeSpeedK < __state)
                visibilityChangeSpeedK = __state;         // remove the foliage slowdown, keep SAIN's own modifiers
        }
    }
}
