using UnityEngine;

namespace DitherPipeline
{
    /// <summary>Spins an object (or a light) around world Y, for checking the shading bands and dither.</summary>
    public class Turntable : MonoBehaviour
    {
        [Tooltip("Degrees per second. Negative spins the other way.")]
        public float degreesPerSecond = 20f;

        void Update()
        {
            transform.Rotate(0f, degreesPerSecond * Time.deltaTime, 0f, Space.World);
        }
    }
}
