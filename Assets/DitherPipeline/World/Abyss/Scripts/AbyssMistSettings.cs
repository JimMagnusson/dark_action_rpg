using UnityEngine;

namespace DitherPipeline.World
{
    /// <summary>
    /// Every tunable value of the Abyss mist (AbyssVolumetricFog), in one asset so it can be tuned in one place:
    /// World/Abyss/AbyssMistSettings, linked from AbyssSettings.mistSettings. Changes apply live, in edit mode
    /// and in Play mode (Tools > Dither Pipeline > Abyss > Select Mist Settings).
    /// </summary>
    [CreateAssetMenu(menuName = "Dither Pipeline/Abyss Mist Settings", fileName = "AbyssMistSettings")]
    public class AbyssMistSettings : ScriptableObject
    {
        [Header("March")]
        [Tooltip("Samples along each view ray.")]
        [Range(16, 128)] public int marchSteps = 64;
        [Tooltip("No mist beyond this distance (m).")]
        public float mistMaxDistance = 1500f;

        [Header("Distance from the camera")]
        [Tooltip("No mist within this distance (m): the area around the player stays clear.")]
        public float mistClearRadius = 6f;
        [Tooltip("The mist is at full strength from this distance (m).")]
        public float mistFullRadius = 35f;

        [Header("Where the mist is")]
        [Tooltip("Mist fills the pit from the floor up to this depth below the rim (m).")]
        public float topDepth = 40f;
        [Tooltip("Height over which the mist fades in at the top and bottom of the pit (m).")]
        public float verticalFade = 80f;
        [Tooltip("Size of a mist puff (m): drifting blobs of thick mist with thin air between them.")]
        public float bankScale = 300f;
        [Tooltip("How much flatter than wide the banks are.")]
        [Range(1f, 4f)] public float bankSquash = 1.5f;
        [Tooltip("Fraction of the air that is inside a puff (0.0175 = 1.75%). Halve it for half as many puffs.")]
        [Range(0f, 0.5f)] public float puffCoverage = 0.0175f;
        [Tooltip("Width of a puff's thinning edge (noise units; bigger = softer, more gradual edges).")]
        [Range(0.01f, 0.2f)] public float bankEdge = 0.06f;
        [Tooltip("Faint mist everywhere outside the puffs (0 = clear air, 0.3 = a light veil).")]
        [Range(0f, 0.5f)] public float thinMist = 0.2f;
        [Tooltip("Extra mist low over each tier floor (0 = none, 1 = twice as thick).")]
        [Range(0f, 2f)] public float floorBoost = 0.4f;
        [Tooltip("Centre height of the floor boost above the tier level (m).")]
        public float floorBoostHeight = 10f;
        [Tooltip("Half thickness of the floor boost (m).")]
        public float floorBoostThickness = 60f;

        [Header("Pattern (like the mist texture)")]
        [Tooltip("Horizontal size of the pattern (m); the sheets use 140.")]
        public float patternScale = 140f;
        [Tooltip("How much flatter than wide the wisps are.")]
        [Range(1f, 10f)] public float verticalSquash = 2.5f;
        [Tooltip("Alpha cutoff; the sheets use 0.72. Higher = less mist.")]
        [Range(0f, 1f)] public float cutoff = 0.77f;
        [Tooltip("How much the dither spreads the cutoff (0.8 like the sheets; 0 = hard edges).")]
        [Range(0f, 1f)] public float ditherAmount = 0.8f;
        [Tooltip("Drift of the mist (m/s).")]
        public Vector3 wind = new Vector3(2.5f, 0f, 1.2f);

        [Header("Shading (taken from the mist material when set)")]
        [Tooltip("Use the row, ambient and wrap of AbyssSettings.mistMaterial.")]
        public bool fromMistMaterial = true;
        public int row = 14;
        [Range(0f, 1f)] public float ambient = 0.75f;
        [Range(0f, 1f)] public float wrap = 0.25f;
        [Tooltip("Scales the mist's brightness before it picks a palette band.")]
        [Range(0f, 1.5f)] public float brightness = 1f;
        [Tooltip("Ambient multiplier in fully enclosed air (caves), from the baked light grid.")]
        [Range(0f, 1f)] public float enclosedAmbient = 0.5f;
        [Tooltip("Dither strength on the shading (1 like the surfaces).")]
        [Range(0f, 1f)] public float shadeDither = 1f;
        [Tooltip("Light grid cell = this x the exposure cell (2 = 32 m).")]
        [Range(1, 4)] public int lightFactor = 2;
        [Tooltip("Let the far-dither fade (DitherDistanceFade) run while the mist is on.")]
        public bool distanceDitherFade = false;
    }
}
