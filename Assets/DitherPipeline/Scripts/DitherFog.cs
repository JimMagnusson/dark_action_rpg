using UnityEngine;

namespace DitherPipeline
{
    /// <summary>
    /// Darkness fog for every RampLit material: with distance, brightness sinks towards the palette's
    /// darkest band, so far scenery turns into dark silhouettes against the sky colour.
    /// Optional depth profile (the Abyss): the fog closes in as the camera descends, and a height fog
    /// darkens everything below a level so the pit reads as a black hole from the rim.
    /// Works in edit mode too. Materials with Fog Amount 0 (the moon) ignore it.
    /// </summary>
    [ExecuteAlways]
    public class DitherFog : MonoBehaviour
    {
        [Tooltip("Distance (m) where the fog begins.")]
        public float start = 9f;
        [Tooltip("Distance (m) where the fog reaches full strength.")]
        public float end = 40f;
        [Range(0f, 1f)] public float strength = 0.85f;

        [Header("Depth profile (off = classic fog)")]
        public bool depthProfile;
        [Tooltip("Camera height where the surface fog (start/end above) applies.")]
        public float surfaceY = 0f;
        [Tooltip("Camera height where the deep fog applies fully.")]
        public float deepY = -300f;
        public float deepStart = 10f;
        public float deepEnd = 90f;

        [Header("Height fog (darkens everything below a level)")]
        [Range(0f, 1f)] public float heightFogStrength = 0f;
        public float heightFogTop = 0f;
        public float heightFogBottom = -300f;
        [Tooltip("Within this distance of the camera the height fog fades out, so the ground at your feet stays visible.")]
        public float heightFogNear = 25f;

        static readonly int FogId = Shader.PropertyToID("_DitherFog");
        static readonly int HeightFogId = Shader.PropertyToID("_DitherHeightFog");

        /// <summary>The fog distances in use right now (after the depth profile).</summary>
        public Vector2 CurrentRange { get; private set; }

        void OnEnable() => Apply();
        void OnValidate() => Apply();
        void LateUpdate() => Apply(); // cheap; follows the camera height and survives domain reloads

        void OnDisable()
        {
            Shader.SetGlobalVector(FogId, Vector4.zero);
            Shader.SetGlobalVector(HeightFogId, Vector4.zero);
        }

        void Apply()
        {
            float s = start, e = end;
            if (depthProfile)
            {
                float t = Mathf.InverseLerp(surfaceY, deepY, transform.position.y);
                t = t * t * (3f - 2f * t);
                s = Mathf.Lerp(start, deepStart, t);
                e = Mathf.Lerp(end, deepEnd, t);
            }
            CurrentRange = new Vector2(s, Mathf.Max(e, s + 0.01f));
            Shader.SetGlobalVector(FogId, new Vector4(s, Mathf.Max(e, s + 0.01f), strength, 0f));
            Shader.SetGlobalVector(HeightFogId, heightFogStrength > 0f
                ? new Vector4(heightFogTop, Mathf.Min(heightFogBottom, heightFogTop - 0.01f), heightFogStrength, Mathf.Max(heightFogNear, 0.01f))
                : Vector4.zero);
        }
    }
}
