using UnityEngine;

namespace DitherPipeline
{
    /// <summary>
    /// Darkness fog for every RampLit material: with distance, brightness sinks towards the palette's
    /// darkest band, so far scenery turns into dark silhouettes against the sky colour.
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

        static readonly int FogId = Shader.PropertyToID("_DitherFog");

        void OnEnable() => Apply();
        void OnValidate() => Apply();
        void Update() => Apply(); // cheap; keeps the global right after domain reloads

        void OnDisable() => Shader.SetGlobalVector(FogId, Vector4.zero);

        void Apply()
        {
            Shader.SetGlobalVector(FogId, new Vector4(start, Mathf.Max(end, start + 0.01f), strength, 0f));
        }
    }
}
