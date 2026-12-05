using UnityEngine;

namespace DitherPipeline
{
    /// <summary>
    /// Stepped fire flicker: changes the light (and the flame objects' scale) at a limited frame rate,
    /// matching the 8-12 fps animation style.
    /// </summary>
    [RequireComponent(typeof(Light))]
    public class TorchFlicker : MonoBehaviour
    {
        public float baseIntensity = 3f;
        [Range(0f, 1f)] public float flicker = 0.35f;
        public float stepsPerSecond = 10f;
        [Tooltip("Optional flame meshes that pulse with the light.")]
        public Transform[] flames;

        Light _light;
        Vector3[] _flameScales;
        float _timer;
        int _seed;

        void OnEnable()
        {
            _light = GetComponent<Light>();
            _seed = Random.Range(0, 10000);
            _flameScales = new Vector3[flames != null ? flames.Length : 0];
            for (int i = 0; i < _flameScales.Length; i++)
                if (flames[i] != null) _flameScales[i] = flames[i].localScale;
        }

        void OnDisable()
        {
            if (_light != null) _light.intensity = baseIntensity;
            for (int i = 0; i < _flameScales.Length; i++)
                if (flames[i] != null) flames[i].localScale = _flameScales[i];
        }

        void Update()
        {
            _timer += Time.deltaTime;
            if (_timer < 1f / Mathf.Max(1f, stepsPerSecond)) return;
            _timer = 0f;

            float n = Mathf.PerlinNoise(_seed, Time.time * 3f) * 0.7f + Random.value * 0.3f; // 0..1
            float k = 1f + (n - 0.5f) * 2f * flicker;
            _light.intensity = baseIntensity * k;
            for (int i = 0; i < _flameScales.Length; i++)
                if (flames[i] != null)
                    flames[i].localScale = Vector3.Scale(_flameScales[i], new Vector3(1f, 0.8f + 0.4f * n, 1f));
        }
    }
}
