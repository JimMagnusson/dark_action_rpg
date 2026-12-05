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
        public float pitRadius = 370f;
        [Range(0f, 0.5f)] public float pitShapeAmp = 0.22f;
        public float rimY = 8f;
        public float pitFloorY = -300f;
        public float floorNoise = 14f;
        [Tooltip("Rubble slope piled up against the pit walls (m).")]
        public float talus = 18f;
        public float lakeLevelAboveFloor = -3f;
        [Tooltip("Vertical distance between wall ledges (m).")]
        public float ledgeSpacing = 50f;
        [Tooltip("How far each ledge steps into the pit (m).")]
        public float ledgeWidth = 15f;
        public float ledgeVariation = 7f;
        [Tooltip("Recess under each ledge lip (m): overhangs.")]
        public float undercut = 7f;

        [Header("Rock noise on steep faces")]
        public float wallNoiseAmp = 7f;
        public float wallNoiseScale = 0.03f;
        [Tooltip("Vertical frequency multiplier: >1 makes horizontal strata.")]
        public float wallNoiseStretch = 2.4f;

        [Header("Spiral path")]
        [Tooltip("Height lost per full turn around the pit (m).")]
        public float spiralPitch = 210f;
        public float spiralWidth = 7f;
        public float spiralThickness = 5f;
        [Tooltip("Angle (degrees) where the path leaves the rim.")]
        public float spiralStartAngle = 200f;

        [Header("Zones (distance from the centre, m)")]
        public float plateauHills = 7f;
        public float beltStart = 640f;
        public float beltEnd = 1080f;
        public float beltHeight = 150f;
        public float terraceSpacing = 26f;
        [Range(0.5f, 0.98f)] public float terraceSharpness = 0.9f;
        public float mountainStart = 1020f;
        public float mountainEnd = 1420f;
        public float mountainHeight = 240f;
        public float edgeStart = 1480f;
        public float edgeEnd = 1760f;
        public float edgeHeight = 470f;
        public float maxHeight = 490f;
        public float warpAmp = 140f;
        public float warpScale = 0.0016f;

        [Header("Canyons and rivers")]
        public float canyonFrequency = 0.5f;
        public float canyonWidth = 75f;
        [Tooltip("Rise of the canyon floor per metre outward from the belt.")]
        public float canyonSlope = 0.07f;
        public float riverWidth = 14f;
        public float riverDepth = 3f;

        [Header("Pillars in the pit")]
        public float pillarCell = 110f;
        [Range(0f, 1f)] public float pillarChance = 0.45f;
        public float pillarRadiusMin = 9f;
        public float pillarRadiusMax = 22f;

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

        [Header("Exposure bake (sky visibility)")]
        public float exposureCell = 16f;
        public int exposureRays = 24;
        [Tooltip("Cavity value (vertex G) where the sky is completely hidden.")]
        [Range(0f, 1f)] public float exposureMin = 0.35f;

        [Header("Palette rows")]
        public int paletteRows = 16;
        public int groundRow = 9, forestFloorRow = 1, stoneRow = 8, greyRow = 14, rustRow = 12, snowRow = 2;

        [Header("Materials")]
        public Material terrainMaterial;
        public Material waterMaterial;

        public float WorldHalfExtent => baseChunkSize * (1 << rootLevel) * 2f;

        public AbyssParams BuildParams()
        {
            uint s = (uint)seed;
            float3 O3(uint salt)
            {
                var a = WorldHash.SeedOffset(s, salt);
                var b = WorldHash.SeedOffset(s, salt + 1000u);
                return new float3(a.x, b.x, a.y);
            }
            return new AbyssParams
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
                ledgeSpacing = Mathf.Max(4f, ledgeSpacing), ledgeWidth = ledgeWidth, ledgeVar = ledgeVariation, undercut = undercut,
                wallNoiseAmp = wallNoiseAmp, wallNoiseScale = wallNoiseScale, wallNoiseStretch = wallNoiseStretch,

                spiralPitch = Mathf.Max(20f, spiralPitch), spiralWidth = spiralWidth, spiralThickness = spiralThickness,
                spiralStartAngle = spiralStartAngle * Mathf.Deg2Rad,

                plateauHills = plateauHills, beltStart = beltStart, beltEnd = beltEnd, beltHeight = beltHeight,
                terraceSpacing = Mathf.Max(2f, terraceSpacing), terraceSharpness = terraceSharpness,
                mountainStart = mountainStart, mountainEnd = mountainEnd, mountainHeight = mountainHeight,
                edgeStart = edgeStart, edgeEnd = edgeEnd, edgeHeight = edgeHeight, maxHeight = maxHeight,
                warpAmp = warpAmp, warpScale = warpScale,

                canyonFreq = canyonFrequency, canyonWidth = canyonWidth, canyonSlope = canyonSlope,
                riverWidth = riverWidth, riverDepth = riverDepth,

                pillarCell = pillarCell, pillarChance = pillarChance, pillarRadiusMin = pillarRadiusMin, pillarRadiusMax = pillarRadiusMax,
            };
        }

        /// <summary>A hash of everything that shapes the terrain (exposure cache key).</summary>
        public uint ShapeHash()
        {
            var json = JsonUtility.ToJson(BuildParams());
            uint h = 2166136261u;
            foreach (char ch in json) { h ^= ch; h *= 16777619u; }
            h ^= (uint)(exposureCell * 100f); h *= 16777619u;
            h ^= (uint)exposureRays; h *= 16777619u;
            return h;
        }
    }
}
