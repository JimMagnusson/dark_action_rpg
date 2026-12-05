using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace DitherPipeline
{
    /// <summary>
    /// Orbiting third-person camera. Click in the Game view to capture the mouse, move the mouse to orbit,
    /// scroll to zoom, Esc to release the cursor. Pulls in when scenery blocks the view.
    /// Works together with LowResCamera on the same camera.
    /// </summary>
    public class ThirdPersonCamera : MonoBehaviour
    {
        public Transform target;
        [Tooltip("Point on the character the camera looks at (height above its feet).")]
        public float targetHeight = 1.5f;
        public float distance = 4.5f;
        public float minDistance = 1.5f, maxDistance = 14f;
        [Tooltip("Metres per mouse-wheel notch.")]
        public float zoomStep = 0.7f;
        [Tooltip("Q / E zoom speed (notches per second while held).")]
        public float keyZoomSpeed = 6f;
        public float mouseSensitivity = 0.12f;
        public float minPitch = -25f, maxPitch = 65f;
        [Tooltip("How quickly the camera follows (higher = snappier).")]
        public float followSharpness = 14f;
        public LayerMask collisionMask = ~0;
        [Tooltip("Gamepad right-stick values below this are ignored (prevents drift).")]
        [Range(0f, 0.5f)] public float stickDeadzone = 0.2f;

        float _yaw, _pitch = 15f;
        Vector3 _smoothedTarget;

        void Start()
        {
            if (target == null) return;
            var e = transform.eulerAngles;
            _yaw = e.y;
            _pitch = Mathf.Clamp(e.x > 180f ? e.x - 360f : e.x, minPitch, maxPitch);
            _smoothedTarget = target.position + Vector3.up * targetHeight;
        }

        void LateUpdate()
        {
            if (target == null) return;
            ReadInput();

            Vector3 focus = target.position + Vector3.up * targetHeight;
            _smoothedTarget = Vector3.Lerp(_smoothedTarget, focus, 1f - Mathf.Exp(-followSharpness * Time.deltaTime));

            var rot = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 back = rot * Vector3.back;
            float d = distance;
            // Pull in when a wall or pillar is between the character and the camera (ignore the character itself).
            var hits = Physics.SphereCastAll(_smoothedTarget, 0.25f, back, distance, collisionMask, QueryTriggerInteraction.Ignore);
            foreach (var h in hits)
                if (!h.transform.IsChildOf(target) && h.distance < d) d = Mathf.Max(minDistance * 0.5f, h.distance);

            transform.position = _smoothedTarget + back * d;
            transform.rotation = rot;
        }

        void ReadInput()
        {
            Vector2 look = Vector2.zero;
            float scroll = 0f;
#if ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            var kb = Keyboard.current;
            if (mouse != null)
            {
                if (mouse.leftButton.wasPressedThisFrame) Cursor.lockState = CursorLockMode.Locked;
                if (Cursor.lockState == CursorLockMode.Locked) look = mouse.delta.ReadValue();
                // Newer Input System versions report about 1 per wheel notch, older ones 120: handle both.
                float raw = mouse.scroll.ReadValue().y;
                scroll = Mathf.Abs(raw) >= 20f ? raw / 120f : raw;
            }
            if (kb != null)
            {
                if (kb.escapeKey.wasPressedThisFrame) Cursor.lockState = CursorLockMode.None;
                // Q / E: zoom in / out while held.
                float keyZoom = (kb.qKey.isPressed ? 1f : 0f) - (kb.eKey.isPressed ? 1f : 0f);
                scroll += keyZoom * keyZoomSpeed * Time.deltaTime;
            }
            // Gamepad look with a deadzone: a resting stick that is slightly off-centre must not turn the camera.
            var pad = Gamepad.current;
            if (pad != null)
            {
                Vector2 stick = pad.rightStick.ReadValue();
                if (stick.magnitude > stickDeadzone)
                    look += stick.normalized * ((stick.magnitude - stickDeadzone) / (1f - stickDeadzone)) * 8f;
            }
#else
            if (Input.GetMouseButtonDown(0)) Cursor.lockState = CursorLockMode.Locked;
            if (Input.GetKeyDown(KeyCode.Escape)) Cursor.lockState = CursorLockMode.None;
            if (Cursor.lockState == CursorLockMode.Locked) look = new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y")) * 10f;
            scroll = Input.mouseScrollDelta.y;
#endif
            _yaw += look.x * mouseSensitivity;
            _pitch = Mathf.Clamp(_pitch - look.y * mouseSensitivity, minPitch, maxPitch);
            distance = Mathf.Clamp(distance - scroll * zoomStep, minDistance, maxDistance);
        }

        void OnEnable() => World.FloatingOrigin.Shifted += OnOriginShift;

        void OnDisable()
        {
            World.FloatingOrigin.Shifted -= OnOriginShift;
            Cursor.lockState = CursorLockMode.None;
        }

        // The procedural world recentres everything on the player now and then; keep the smoothing continuous.
        void OnOriginShift(Vector3 delta) => _smoothedTarget -= delta;
    }
}
