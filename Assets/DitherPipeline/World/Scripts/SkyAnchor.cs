using UnityEngine;

namespace DitherPipeline.World
{
    /// <summary>Keeps a sky object (the moon) at a fixed offset from the camera, so it never gets closer.</summary>
    [ExecuteAlways]
    public class SkyAnchor : MonoBehaviour
    {
        public Transform target;
        public Vector3 offset = new Vector3(0f, 55f, -95f);

        void LateUpdate()
        {
            if (target == null && Camera.main != null) target = Camera.main.transform;
            if (target != null) transform.position = target.position + offset;
        }
    }
}
