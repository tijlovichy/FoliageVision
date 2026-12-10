using EFT;
using EFT.Ballistics;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace tijlovichy.FoliageVision
{
    // ─────────────────────────────────────────────────────────────────────────
    // "Is this collider foliage?" and "how much foliage is between the bot and you?"
    //
    // Detection order (first one that gives an answer wins):
    //  1. EFT's own label: a BallisticCollider on the same object. Its material tells what
    //     bullets hit there: GrassHigh / GrassLow = foliage, anything else (wood, stone...) = solid.
    //  2. The same label on its siblings (objects under the same parent), but only if they all agree.
    //     Bushes often keep the vision collider and the ballistic collider on separate child objects.
    //  3. The old fallback: the object's layer name or its (parent's) name contains "bush", "grass", ...
    //
    // Every answer is cached per collider, so the expensive part runs once per object per raid.
    // ─────────────────────────────────────────────────────────────────────────
    internal static class FoliageDetection
    {
        // Fallback names (lower case, "contains" match). Only used when EFT's material label is missing.
        private static readonly string[] FoliageNames =
        {
            "bush", "filbert", "fibert", "plant", "grass", "fern", "shrub", "leaves", "foliage", "hedge"
        };

        private const int MaxSiblingsToCheck = 32;   // don't scan huge "group" parents
        private const int MaxClassificationLogs = 200;

        private static readonly Dictionary<int, bool> Cache = new Dictionary<int, bool>();
        private static int _classificationLogs;

        private static readonly RaycastHit[] ForwardHits = new RaycastHit[16];
        private static readonly RaycastHit[] BackwardHits = new RaycastHit[16];
        private static readonly Collider[] EntryColliders = new Collider[17];
        private static readonly float[] EntryDistances = new float[17];

        // Thickness breakdown for the [Diag] line, e.g. "Bush_03 0.8 + TerrainGrass_1_3 2.4 (to you)".
        // Only built while the diagnostic log is on: it makes a string per measured ray.
        private static readonly StringBuilder Breakdown = new StringBuilder(128);
        public static string LastBreakdown = "";

        // "Is the player standing inside a bush?" - worked out at most once per frame per player.
        private static readonly Collider[] Overlaps = new Collider[16];
        private static Player _insidePlayer;
        private static int _insideFrame = -1;
        private static string _insideName;

        public static bool IsFoliage(Collider collider)
        {
            int id = collider.GetInstanceID();
            if (Cache.TryGetValue(id, out bool cached))
                return cached;

            if (Cache.Count > 20000)
                Cache.Clear();                       // safety valve, e.g. after many raids

            bool? byMaterial = MaterialVerdict(collider, out string how);
            bool result = byMaterial ?? NameVerdict(collider, out how);
            Cache[id] = result;

            // Log each new object once, so you can check in the log WHY something counted (or not).
            if (FoliageVisionCore.DiagnosticLog && _classificationLogs < MaxClassificationLogs)
            {
                _classificationLogs++;
                string parent = collider.transform.parent != null ? collider.transform.parent.name : "-";
                Plugin.LogSource.LogInfo($"[Foliage] {Describe(collider)} parent={parent} -> foliage={result} ({how})");
            }
            return result;
        }

        private static bool IsGrass(MaterialType material) =>
            material == MaterialType.GrassHigh || material == MaterialType.GrassLow;

        // null = "EFT gives no label here, ask the fallback"
        private static bool? MaterialVerdict(Collider collider, out string how)
        {
            BallisticCollider own = collider.GetComponent<BallisticCollider>();
            if (own != null)
            {
                how = $"own material {own.TypeOfMaterial}";
                return IsGrass(own.TypeOfMaterial);
            }

            Transform parent = collider.transform.parent;
            if (parent != null && parent.childCount <= MaxSiblingsToCheck)
            {
                int grass = 0, solid = 0;
                for (int i = 0; i < parent.childCount; i++)
                {
                    BallisticCollider sibling = parent.GetChild(i).GetComponent<BallisticCollider>();
                    if (sibling == null)
                        continue;
                    if (IsGrass(sibling.TypeOfMaterial)) grass++;
                    else solid++;
                }
                if (grass > 0 && solid == 0)
                {
                    how = $"siblings: {grass} grass";
                    return true;
                }
                if (solid > 0 && grass == 0)
                {
                    how = $"siblings: {solid} solid";
                    return false;
                }
                // mixed or none: no clear answer
            }

            how = "";
            return null;
        }

        private static bool NameVerdict(Collider collider, out string how)
        {
            string layer = LayerMask.LayerToName(collider.gameObject.layer);
            if (NameIsFoliage(layer))
            {
                how = $"layer name {layer}";
                return true;
            }
            Transform t = collider.transform;
            for (int level = 0; level < 3 && t != null; level++, t = t.parent)
            {
                if (NameIsFoliage(t.name))
                {
                    how = $"name '{t.name}'";
                    return true;
                }
            }
            how = "no foliage label or name";
            return false;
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

        // ── Cover: "is this collider part of a bush?" ──
        // Stricter than IsFoliage. A bush in EFT has two colliders: a soft AICollider (layer Foliage) and,
        // under it, a LOD0Collider labelled WoodThick (its stems). IsFoliage calls the LOD0Collider solid,
        // which is right for vision but wrong for cover: the bot then thinks a filbert bush is as good as
        // a tree trunk. Here a collider also counts as bush when it or one of its 2 parents has a foliage
        // name (filbert, bush, fern...). Only 2 levels, so a map folder such as "Foliage_group" above the
        // trees is never reached. A tree trunk sits under "pine01" or similar, so it stays solid.
        private static readonly Dictionary<int, bool> CoverCache = new Dictionary<int, bool>();

        public static bool IsBushForCover(Collider collider)
        {
            int id = collider.GetInstanceID();
            if (CoverCache.TryGetValue(id, out bool cached))
                return cached;
            if (CoverCache.Count > 20000)
                CoverCache.Clear();

            bool result = IsFoliage(collider);
            Transform t = collider.transform;
            for (int level = 0; level < 3 && t != null && !result; level++, t = t.parent)
                result = NameIsFoliage(t.name);      // the collider itself and up to 2 parents
            CoverCache[id] = result;
            return result;
        }

        // For the [Cover] log: "LOD0Collider < AICollider < filbert_big01"
        public static string DescribeWithParents(Collider collider)
        {
            if (collider == null)
                return "";
            string text = collider.name;
            Transform t = collider.transform.parent;
            for (int i = 0; i < 2 && t != null; i++, t = t.parent)
                text += " < " + t.name;
            return text;
        }

        public static string Describe(Collider collider) =>
            collider == null ? "" : $"{collider.name} [layer {LayerMask.LayerToName(collider.gameObject.layer)}]";

        // SAIN's ray only tells us the FIRST thing it hit. If that is foliage, look at the rest of the line:
        //  - forward ray (first hit -> you): every hit must be foliage, and gives where each bush STARTS
        //  - backward ray (you -> first hit): gives where each bush ENDS
        // thickness = sum over all bushes of (end - start) = metres of foliage the bot looks through.
        // If you sit INSIDE a bush, the backward ray starts inside it and doesn't hit it: then it "ends" at you.
        //
        // checkSolids: also cast the whole line against solid geometry. Only needed for SAIN's Vision
        //   ray: its AI mask holds just bush and tree colliders, so it can never hit a hill or a wall.
        //   The LineOfSight and Shoot masks already contain solids, so for them it would be a wasted ray.
        // measureThickness: false skips the backward ray when nobody needs the thickness
        //   (Shoot rays, which reuse the thickness measured on the eye rays).

        // The mask SAIN's LineOfSight ray uses: terrain and solid objects, without grass.
        private static int SolidMask => LayersMaskController.HighPolyWithTerrainNoGrassMask;

        public static bool OnlyFoliageInTheWay(RaycastHit firstHit, Vector3 target, int mask,
            bool checkSolids, bool measureThickness, out string blocker, out float thickness)
        {
            blocker = "";
            thickness = 0f;
            if (!IsFoliage(firstHit.collider))
            {
                blocker = Describe(firstHit.collider);
                return false;
            }

            Vector3 toTarget = target - firstHit.point;
            float distance = toTarget.magnitude;
            if (distance < 0.1f)
            {
                thickness = distance;
                return true;
            }
            Vector3 dir = toTarget / distance;

            // Whole-line solid check. SAIN's Vision ray uses the AI mask, which only contains bushes
            // and trees: it never hits terrain, walls or rocks. So "only foliage on the AI mask" can
            // still mean "behind a hill". Cast the bot's real line of sight (eye -> you) against
            // solid geometry; anything there that isn't foliage blocks. The eye position isn't passed
            // in, but the ray started firstHit.distance before the first hit, along the same line.
            if (checkSolids)
            {
                Vector3 eye = firstHit.point - dir * firstHit.distance;
                float lineLength = firstHit.distance + distance;
                int solids = Physics.RaycastNonAlloc(eye, dir, ForwardHits, lineLength - 0.06f, SolidMask);
                for (int i = 0; i < solids; i++)
                {
                    Collider c = ForwardHits[i].collider;
                    if (c != null && !IsFoliage(c))
                    {
                        blocker = Describe(c);
                        return false;
                    }
                }
            }

            int entries = 0;
            EntryColliders[entries] = firstHit.collider;
            EntryDistances[entries++] = 0f;

            // Forward: from 1 cm past the first hit to (almost) you
            int count = Physics.RaycastNonAlloc(firstHit.point + dir * 0.01f, dir, ForwardHits, distance - 0.06f, mask);
            for (int i = 0; i < count; i++)
            {
                Collider c = ForwardHits[i].collider;
                if (c == null)
                    continue;
                if (!IsFoliage(c))
                {
                    blocker = Describe(c);
                    ClearEntries(entries);
                    return false;                    // a wall / rock / trunk behind the bush
                }
                if (IndexOf(c, entries) < 0 && entries < EntryColliders.Length)
                {
                    EntryColliders[entries] = c;
                    EntryDistances[entries++] = ForwardHits[i].distance + 0.01f;
                }
            }

            if (!measureThickness)
            {
                ClearEntries(entries);
                return true;
            }

            // Backward: from you to the first hit
            bool diag = FoliageVisionCore.DiagnosticLog;
            if (diag)
                Breakdown.Length = 0;
            int back = Physics.RaycastNonAlloc(target, -dir, BackwardHits, distance - 0.01f, mask);
            for (int e = 0; e < entries; e++)
            {
                float exit = distance;               // default: the bush only ends at you
                bool toYou = true;
                for (int i = 0; i < back; i++)
                {
                    if (BackwardHits[i].collider == EntryColliders[e])
                    {
                        exit = distance - BackwardHits[i].distance;
                        toYou = false;
                        break;
                    }
                }
                float segment = Mathf.Max(0f, exit - EntryDistances[e]);
                thickness += segment;
                if (diag)
                {
                    if (Breakdown.Length > 0)
                        Breakdown.Append(" + ");
                    Breakdown.Append(EntryColliders[e].name).Append(' ').Append(segment.ToString("0.0"));
                    if (toYou)
                        Breakdown.Append(" (to you)");
                }
                EntryColliders[e] = null;            // don't keep objects alive through the static array
            }
            thickness = Mathf.Min(thickness, 10f);
            if (diag)
                LastBreakdown = Breakdown.ToString();
            return true;
        }

        // Is the player standing inside foliage right now? A small sphere around the hips, checked against
        // the same layers SAIN's eye rays use (bush AI colliders, and solid/terrain without grass).
        // Used for the rustling noise. Cached per frame, because every nearby bot asks about the same player.
        // name: the bush the player is in, for the log.
        public static bool InsideFoliage(Player player, out string name)
        {
            int frame = Time.frameCount;
            if (frame != _insideFrame || player != _insidePlayer)
            {
                _insideFrame = frame;
                _insidePlayer = player;
                _insideName = null;
                int mask = LayersMaskController.AI | LayersMaskController.HighPolyWithTerrainNoGrassMask;
                int count = Physics.OverlapSphereNonAlloc(player.Position + Vector3.up * 0.6f, 0.5f, Overlaps, mask,
                    QueryTriggerInteraction.Collide);
                for (int i = 0; i < count; i++)
                {
                    Collider c = Overlaps[i];
                    if (_insideName == null && c != null && IsFoliage(c))
                        _insideName = c.name;
                    Overlaps[i] = null;              // don't keep objects alive through the static array
                }
            }
            name = _insideName;
            return name != null;
        }

        private static void ClearEntries(int count)
        {
            for (int i = 0; i < count; i++)
                EntryColliders[i] = null;            // don't keep objects alive through the static array
        }

        private static int IndexOf(Collider c, int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (EntryColliders[i] == c)
                    return i;
            }
            return -1;
        }
    }
}
