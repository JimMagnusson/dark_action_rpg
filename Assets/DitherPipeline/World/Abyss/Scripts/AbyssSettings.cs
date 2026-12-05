using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace DitherPipeline.World
{
    /// <summary>
    /// Settings for the Abyss world: one bounded world with a sinkhole in the centre, a terraced
    /// cliff belt, a mountain ring and a world wall. Generated from the seed; nothing is stored.
    /// </summary>
    [CreateAssetMenu(menuName = "Dither Pipeline/Abyss Settings", fileName = "AbyssSettings")]
    public class AbyssSettings : ScriptableObject
    {
        public int seed = 1337;

        [Header("Pit")]
        public float pitRadius = 540f;
        [Range(0f, 0.5f)] public float pitShapeAmp = 0.18f;
        public float rimY = 8f;
        public float pitFloorY = -5000f;
        public float floorNoise = 20f;
        [Tooltip("Rubble slope piled up against the pit walls (m).")]
        public float talus = 30f;
        public float lakeLevelAboveFloor = -3f;
        [Tooltip("Vertical distance between wall ledges (m).")]
        public float ledgeSpacing = 55f;
        [Tooltip("How far each ledge steps into the pit (m).")]
        public float ledgeWidth = 20f;
        public float ledgeVariation = 7f;
        [Tooltip("Recess under each ledge lip (m): overhangs.")]
        public float undercut = 7f;
        [Tooltip("Ledge width kept on sheer walls, as a fraction of ledgeWidth (0 = no ledges there).")]
        public float sheerLedgeFraction = 0.45f;

        [Header("Bell (the pit widens below the mouth)")]
        [Tooltip("Full radius of the bell below the throat (m). The mouth keeps pitRadius. Keep inside the world (about 1900 m with root level 5).")]
        public float bellRadius = 1500f;
        [Tooltip("Depth below the rim where the throat starts to flare (m).")]
        public float bellThroat = 120f;
        [Tooltip("Height of the domed ceiling over which the throat flares out to the bell (m).")]
        public float bellFlare = 350f;

        [Header("Tiers (floors across the bell)")]
        [Tooltip("Broad floors to explore, one every tierSpacing below tierFirstDepth. 0 = an open shaft.")]
        public int tierCount = 2;
        public float tierFirstDepth = 550f;
        public float tierSpacing = 450f;
        [Tooltip("Rolling hills on the tier tops (m).")]
        public float tierHills = 22f;
        [Tooltip("Rock under the top (m): thinner towards the lips.")]
        public Vector2 tierThickness = new Vector2(30f, 70f);
        [Tooltip("Radius of the light well, the irregular opening near the axis that lets daylight down (m).")]
        public float wellRadius = 380f;
        [Tooltip("How far each tier's well is shifted off the axis (m), so the drops do not line up.")]
        public float wellShift = 220f;
        [Tooltip("Chasm spacing: noise frequency (1/m).")]
        public float chasmFrequency = 0.0022f;
        [Tooltip("Typical chasm width (m).")]
        public float chasmWidth = 90f;
        [Tooltip("Fraction of the tier crossed by chasms (the rest is unbroken floor).")]
        [Range(0f, 1f)] public float chasmCoverage = 0.6f;
        [Tooltip("Big drop hole spacing: noise frequency (1/m).")]
        public float holeFrequency = 0.0012f;
        [Range(0f, 1f)] public float holeCoverage = 0.35f;

        [Header("Rock noise on steep faces")]
        public float wallNoiseAmp = 7f;
        public float wallNoiseScale = 0.03f;
        [Tooltip("Vertical frequency multiplier: >1 makes horizontal strata.")]
        public float wallNoiseStretch = 2.4f;

        [Header("Spiral path")]
        [Tooltip("A walkable shelf spiralling down the wall. Off: the way down is climbing (grapple and ledges).")]
        public bool spiralPath = false;
        [Tooltip("Height lost per full turn around the pit (m).")]
        public float spiralPitch = 340f;
        public float spiralWidth = 7f;
        public float spiralThickness = 5f;
        [Tooltip("Angle (degrees) where the path leaves the rim.")]
        public float spiralStartAngle = 200f;

        [Header("Zones (distance from the centre, m)")]
        public float plateauHills = 7f;
        public float beltStart = 860f;
        public float beltEnd = 1250f;
        public float beltHeight = 160f;
        public float terraceSpacing = 26f;
        [Range(0.5f, 0.98f)] public float terraceSharpness = 0.9f;
        public float mountainStart = 1200f;
        public float mountainEnd = 1580f;
        public float mountainHeight = 240f;
        public float edgeStart = 1620f;
        public float edgeEnd = 1880f;
        public float edgeHeight = 470f;
        public float maxHeight = 490f;
        public float warpAmp = 120f;
        public float warpScale = 0.0016f;

        [Header("Canyons and rivers")]
        public float canyonFrequency = 0.5f;
        public float canyonWidth = 75f;
        [Tooltip("Rise of the canyon floor per metre outward from the belt.")]
        public float canyonSlope = 0.07f;
        public float riverWidth = 14f;
        public float riverDepth = 3f;

        [Header("Wall features")]
        [Tooltip("Buttresses, bays, shelves, spires and pillars on the pit wall.")]
        public bool wallFeatures = true;
        [Tooltip("Relief cells (m): along the wall, down the wall. Each holds at most one buttress or bay.")]
        public Vector2 reliefCell = new Vector2(150f, 500f);
        [Range(0f, 1f)] public float reliefChance = 0.6f;
        [Tooltip("Fraction of relief features that are bays (recesses) instead of buttresses.")]
        [Range(0f, 1f)] public float bayShare = 0.4f;
        public float buttressDepth = 60f;
        public float bayDepth = 40f;

        [Tooltip("Shelf cells (m): along the wall, down the wall. Sizes are clamped to fit the cells.")]
        public Vector2 shelfCell = new Vector2(230f, 170f);
        [Range(0f, 1f)] public float shelfChance = 0.4f;
        [Tooltip("Half-length along the wall (m).")]
        public Vector2 shelfAlong = new Vector2(45f, 135f);
        [Tooltip("How far out from the wall (m).")]
        public Vector2 shelfOut = new Vector2(35f, 130f);
        [Tooltip("Rock under the flat top at its middle (m); deeper where it meets the wall.")]
        public Vector2 shelfThickness = new Vector2(20f, 55f);
        [Range(0f, 1f)] public float spireChance = 0.3f;
        public Vector2 spireRadius = new Vector2(8f, 22f);
        public Vector2 spireHeight = new Vector2(30f, 110f);

        [Tooltip("Tall columns standing off the wall, tapering to a point below, braced to the wall by an arm.")]
        public bool wallPillars = true;
        [Tooltip("Pillar cells (m): along the wall, down the wall.")]
        public Vector2 pillarCell = new Vector2(420f, 900f);
        [Range(0f, 1f)] public float pillarChance = 0.45f;
        public Vector2 pillarRadius = new Vector2(16f, 40f);
        [Tooltip("Gap between the wall and the pillar (m).")]
        public Vector2 pillarGap = new Vector2(15f, 55f);
        public Vector2 pillarLength = new Vector2(220f, 650f);

        [Header("Streaming (octree of cubic chunks)")]
        [Tooltip("Edge of a finest-level chunk (m).")]
        public float baseChunkSize = 32f;
        [Tooltip("Cells per chunk edge at every level (finest voxel = baseChunkSize / cells).")]
        public int cellsPerChunk = 32;
        [Tooltip("Coarsest level: chunk edge = baseChunkSize * 2^rootLevel.")]
        public int rootLevel = 5;
        [Tooltip("A chunk splits when the player is closer than lodFactor * its size.")]
        public float lodFactor = 1.6f;
        [Tooltip("Chunks at this level or finer get colliders.")]
        public int colliderMaxLevel = 1;
        public int maxConcurrentJobs = 24;
        public int maxAppliesPerFrame = 6;
        [Tooltip("The octree centres this many seconds ahead of the player's velocity, so a fall streams in before it arrives.")]
        public float streamLeadSeconds = 1.5f;
        [Tooltip("Cap on that look-ahead (m).")]
        public float streamLeadMax = 120f;

        [Header("Exposure bake (sky visibility)")]
        public float exposureCell = 16f;
        [Tooltip("The bake only goes this far below the rim. Deeper, sky exposure fades out with depth (a deep shaft sees almost no sky), so a very deep pit costs no more to bake.")]
        public float exposureMaxDepth = 1200f;
        public int exposureRays = 24;
        [Tooltip("Cavity value (vertex G) where the sky is completely hidden.")]
        [Range(0f, 1f)] public float exposureMin = 0.35f;

        [Header("Scatter (layered biggest first)")]
        [Tooltip("Simplified meshes with distance and dithered cross-fades. Off = full detail only with a hard cut-off (for comparison).")]
        public bool scatterLods = true;
        [Tooltip("Placed in list order; later layers keep clear of earlier ones.")]
        public List<AbyssLayer> layers = new List<AbyssLayer>();
        [Tooltip("Radius around the spawn point kept free of scatter that avoids the path (m).")]
        public float spawnClearRadius = 12f;

        [Header("Grass (on up-facing ground of the finest chunks)")]
        public bool grassEnabled = true;
        [Tooltip("Blades per square metre at full density.")]
        public float grassPerSquareMetre = 9f;
        public int grassMaxPerChunk = 30000;
        public Vector2 grassHeight = new Vector2(0.3f, 0.75f);
        public Vector2 grassWidth = new Vector2(0.09f, 0.16f);
        [Tooltip("Sky exposure below which grass thins out (moss and bare rock in the dark).")]
        public float grassMinExposure = 0.35f;
        public Material grassMaterial;

        [Header("Waterfalls and mist")]
        public bool waterfalls = true;
        [Tooltip("Waterfalls break up into spray after this drop (m) instead of falling the whole depth.")]
        public float waterfallMaxDrop = 700f;
        public bool pitMist = false;
        [Tooltip("Mist layers between the floor and this depth below the rim.")]
        public float mistTopDepth = 160f;
        public int mistLayers = 7;
        public Material waterfallMaterial;
        public Material mistMaterial;

        [Header("Debug")]
        [Tooltip("Distance, depth and height fog on the camera. Off for now to judge draw distance; applied live in play mode.")]
        public bool fogEnabled = false;

        [Header("Palette rows")]
        public int paletteRows = 16;
        public int groundRow = 9, forestFloorRow = 1, stoneRow = 8, greyRow = 14, rustRow = 12, snowRow = 2;

        [Header("Materials")]
        public Material terrainMaterial;
        public Material waterMaterial;

        public float WorldHalfExtent => baseChunkSize * (1 << rootLevel) * 2f;
        public float PitDepth => rimY - pitFloorY;

        public AbyssParams BuildParams()
        {
            uint s = (uint)seed;
            float3 O3(uint salt)
            {
                var a = WorldHash.SeedOffset(s, salt);
                var b = WorldHash.SeedOffset(s, salt + 1000u);
                return new float3(a.x, b.x, a.y);
            }
            var p = new AbyssParams
            {
                seed = s,
                oWarp = WorldHash.SeedOffset(s, 101), oWarp2 = WorldHash.SeedOffset(s, 102),
                oPit = WorldHash.SeedOffset(s, 103), oHills = WorldHash.SeedOffset(s, 104),
                oBelt = WorldHash.SeedOffset(s, 105), oTerrace = WorldHash.SeedOffset(s, 106),
                oMount = WorldHash.SeedOffset(s, 107), oCanyon = WorldHash.SeedOffset(s, 108),
                oCanyonGate = WorldHash.SeedOffset(s, 109), oFloor = WorldHash.SeedOffset(s, 110),
                oForest = WorldHash.SeedOffset(s, 111), oSheer = WorldHash.SeedOffset(s, 112),
                oLedge = O3(113) * 0.01f, oRock = O3(114) * 0.1f, oRock2 = O3(115) * 0.1f,

                pitRadius = pitRadius, pitShapeAmp = pitShapeAmp, rimY = rimY, pitFloorY = pitFloorY,
                floorNoise = floorNoise, talus = talus, lakeY = pitFloorY + lakeLevelAboveFloor,
                ledgeSpacing = Mathf.Max(4f, ledgeSpacing), ledgeWidth = ledgeWidth, ledgeVar = ledgeVariation, undercut = undercut, sheerLedge = Mathf.Clamp01(sheerLedgeFraction),
                wallNoiseAmp = wallNoiseAmp, wallNoiseScale = wallNoiseScale, wallNoiseStretch = wallNoiseStretch,

                bellRadius = Mathf.Max(pitRadius, bellRadius), bellThroat = Mathf.Max(0f, bellThroat), bellFlare = Mathf.Max(1f, bellFlare),
                tierCount = Mathf.Max(0, tierCount), tierFirstDepth = tierFirstDepth, tierSpacing = Mathf.Max(100f, tierSpacing), tierHills = tierHills,
                tierThickness = new float2(Mathf.Max(5f, tierThickness.x), Mathf.Max(tierThickness.x, tierThickness.y)), oTier = WorldHash.SeedOffset(s, 116),
                wellRadius = wellRadius, wellShift = wellShift,
                chasmFreq = Mathf.Max(1e-4f, chasmFrequency), chasmWidth = chasmWidth, chasmCoverage = chasmCoverage,
                holeFreq = Mathf.Max(1e-4f, holeFrequency), holeCoverage = holeCoverage,

                spiralPitch = Mathf.Max(20f, spiralPitch), spiralWidth = spiralWidth, spiralThickness = spiralThickness,
                spiralStartAngle = spiralStartAngle * Mathf.Deg2Rad, spiral = spiralPath ? 1 : 0,

                plateauHills = plateauHills, beltStart = beltStart, beltEnd = beltEnd, beltHeight = beltHeight,
                terraceSpacing = Mathf.Max(2f, terraceSpacing), terraceSharpness = terraceSharpness,
                mountainStart = mountainStart, mountainEnd = mountainEnd, mountainHeight = mountainHeight,
                edgeStart = edgeStart, edgeEnd = edgeEnd, edgeHeight = edgeHeight, maxHeight = maxHeight,
                warpAmp = warpAmp, warpScale = warpScale,

                canyonFreq = canyonFrequency, canyonWidth = canyonWidth, canyonSlope = canyonSlope,
                riverWidth = riverWidth, riverDepth = riverDepth,

            };
            BuildFeatureParams(ref p);
            return p;
        }

        /// <summary>Wall feature sizes, clamped so each stays within 0.8 of a cell of its own (the lookup only checks neighbours).</summary>
        void BuildFeatureParams(ref AbyssParams p)
        {
            static float2 Clamp2(Vector2 v, float max) => new float2(Mathf.Min(v.x, max), Mathf.Min(Mathf.Max(v.x, v.y), max));
            p.features = wallFeatures ? 1 : 0;
            p.pillars = wallFeatures && wallPillars ? 1 : 0;
            p.reliefCell = new float2(Mathf.Max(20f, reliefCell.x), Mathf.Max(20f, reliefCell.y));
            p.reliefChance = reliefChance; p.bayShare = bayShare;
            p.buttressDepth = Mathf.Max(0f, buttressDepth); p.bayDepth = Mathf.Clamp(bayDepth, 0f, 45f);
            p.shelfCell = new float2(Mathf.Max(20f, shelfCell.x), Mathf.Max(20f, shelfCell.y));
            p.shelfChance = shelfChance;
            p.shelfAlong = Clamp2(shelfAlong, p.shelfCell.x * 0.8f / 1.35f);
            p.shelfOut = Clamp2(shelfOut, 150f);
            p.shelfThickness = Clamp2(shelfThickness, p.shelfCell.y * 0.8f / 2.3f);
            p.spireChance = spireChance;
            p.spireRadius = Clamp2(spireRadius, 40f);
            p.spireHeight = Clamp2(spireHeight, p.shelfCell.y * 0.75f);
            p.pillarCell = new float2(Mathf.Max(50f, pillarCell.x), Mathf.Max(100f, pillarCell.y));
            p.pillarChance = pillarChance;
            p.pillarRadius = Clamp2(pillarRadius, 60f);
            p.pillarGap = Clamp2(pillarGap, 120f);
            p.pillarLength = Clamp2(pillarLength, p.pillarCell.y * 0.8f);
            p.featureReach = Mathf.Max(p.shelfOut.y * 1.35f + 6f, p.pillarGap.y + p.pillarRadius.y * 2.4f + 8f);
        }

        /// <summary>Exposure grid bounds: the whole world, from below the pit floor to above the highest peak.</summary>
        public void ExposureBounds(out float3 min, out int3 dims)
        {
            float half = WorldHalfExtent;
            int nxz = Mathf.CeilToInt(half * 2f / exposureCell);
            float yMin = Mathf.Floor((Mathf.Max(pitFloorY, rimY - exposureMaxDepth) - 120f) / exposureCell) * exposureCell;
            int ny = Mathf.CeilToInt((maxHeight + 80f - yMin) / exposureCell);
            min = new float3(-half, yMin, -half);
            dims = new int3(nxz, ny, nxz);
        }

        /// <summary>A hash of everything that shapes the terrain (exposure cache key).</summary>
        public uint ShapeHash()
        {
            var json = JsonUtility.ToJson(BuildParams());
            uint h = 2166136261u;
            foreach (char ch in json) { h ^= ch; h *= 16777619u; }
            h ^= (uint)(exposureCell * 100f); h *= 16777619u;
            h ^= (uint)exposureMaxDepth; h *= 16777619u;
            h ^= (uint)exposureRays; h *= 16777619u;
            return h;
        }

        /// <summary>Default layers, biggest first (PEAK-style): boulders, trees, roots, rocks, shrubs.</summary>
        public void ResetLayers()
        {
            float deep = rimY - 60f;
            layers = new List<AbyssLayer>
            {
                new AbyssLayer
                {
                    name = "Boulders", meshKind = ProceduralMeshKind.Boulder, cellSize = 16f, maxLevel = 3, maxDensity = 0.35f,
                    densityLow = 0.3f, densityHigh = 0.75f, minNormalY = 0.35f, clearance = 3f,
                    scaleRange = new Vector2(1.6f, 4.2f), alignToNormal = 0.6f, sink = 0.35f,
                    renderDistance = 700f, collider = ColliderShape.Sphere, colliderRadius = 1.1f, colliderDistance = 60f,
                },
                new AbyssLayer
                {
                    name = "Pines", meshKind = ProceduralMeshKind.Pine, cellSize = 8f, maxLevel = 3, maxDensity = 0.55f,
                    densityLow = 0.25f, densityHigh = 0.6f, forestWeight = 0.85f, minNormalY = 0.8f, minExposure = 0.45f,
                    minY = deep, clearance = 1.6f, scaleRange = new Vector2(0.8f, 1.35f), maxTilt = 4f, sink = 0.3f,
                    renderDistance = 750f, collider = ColliderShape.Capsule, colliderRadius = 0.35f, colliderHeight = 6f, colliderDistance = 45f,
                },
                new AbyssLayer
                {
                    name = "Dead Trees", meshKind = ProceduralMeshKind.DeadTree, cellSize = 16f, maxLevel = 2, maxDensity = 0.45f,
                    densityLow = 0.2f, densityHigh = 0.7f, minNormalY = 0.75f, maxExposure = 0.7f,
                    maxY = deep, clearance = 2f, scaleRange = new Vector2(0.9f, 1.6f), maxTilt = 10f, sink = 0.3f,
                    renderDistance = 300f, collider = ColliderShape.Capsule, colliderRadius = 0.3f, colliderHeight = 5f, colliderDistance = 45f,
                },
                new AbyssLayer
                {
                    name = "Hanging Roots", meshKind = ProceduralMeshKind.HangingRoots, cellSize = 4f, maxLevel = 1, maxDensity = 0.3f,
                    densityLow = 0.45f, densityHigh = 0.8f, minNormalY = -0.25f, maxNormalY = 0.3f, maxExposure = 0.85f,
                    maxY = rimY + 4f, avoidPath = false, hang = true, clearance = 0.5f,
                    scaleRange = new Vector2(0.8f, 1.8f), castShadows = false, renderDistance = 140f,
                },
                new AbyssLayer
                {
                    name = "Rocks", meshKind = ProceduralMeshKind.Rock, cellSize = 4f, maxLevel = 1, maxDensity = 0.3f,
                    densityLow = 0.3f, densityHigh = 0.8f, minNormalY = 0.5f, clearance = 0.6f,
                    scaleRange = new Vector2(0.6f, 1.6f), alignToNormal = 0.7f, sink = 0.15f, castShadows = false, renderDistance = 120f,
                },
                new AbyssLayer
                {
                    name = "Shrubs", meshKind = ProceduralMeshKind.DeadBush, cellSize = 2f, maxLevel = 0, maxDensity = 0.35f,
                    densityLow = 0.35f, densityHigh = 0.75f, forestWeight = -0.3f, minNormalY = 0.7f, clearance = 0.4f,
                    scaleRange = new Vector2(1f, 2.2f), maxTilt = 8f, sink = 0.05f, castShadows = false, renderDistance = 60f,
                },
            };
        }
    }
}
