using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace DitherPipeline
{
    /// <summary>
    /// Simple third-person movement: WASD moves relative to the camera, the character turns to face
    /// the direction of travel, Shift walks. Drives the Animator's "Speed" parameter (0 idle, 0.5 walk, 1 run).
    /// Left mouse = "Attack", right mouse = "AttackAlt" (when the cursor is captured); no movement while attacking.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public class PlayerController : MonoBehaviour
    {
        public float runSpeed = 4.5f;
        public float walkSpeed = 1.6f;
        [Tooltip("Degrees per second the character turns towards the movement direction.")]
        public float turnSpeed = 720f;
        public float gravity = -20f;
        [Tooltip("Camera used for camera-relative movement. Defaults to Camera.main.")]
        public Transform cameraTransform;

        CharacterController _cc;
        Animator _animator;
        float _verticalVelocity;
        static readonly int SpeedId = Animator.StringToHash("Speed");
        static readonly int AttackId = Animator.StringToHash("Attack");
        static readonly int AttackAltId = Animator.StringToHash("AttackAlt");

        void Awake()
        {
            _cc = GetComponent<CharacterController>();
            _animator = GetComponentInChildren<Animator>();
            if (cameraTransform == null && Camera.main != null) cameraTransform = Camera.main.transform;
        }

        bool IsAttacking =>
            _animator != null && _animator.runtimeAnimatorController != null &&
            (_animator.GetCurrentAnimatorStateInfo(0).IsTag("Attack") ||
             (_animator.IsInTransition(0) && _animator.GetNextAnimatorStateInfo(0).IsTag("Attack")));

        void Update()
        {
            Vector2 input = ReadMove(out bool walk);
            ReadAttacks();
            if (IsAttacking) input = Vector2.zero; // plant the feet during attacks

            // Camera-relative direction on the ground plane.
            Vector3 fwd = cameraTransform != null ? cameraTransform.forward : Vector3.forward;
            fwd.y = 0f;
            fwd = fwd.sqrMagnitude > 0.001f ? fwd.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            Vector3 move = fwd * input.y + right * input.x;
            if (move.sqrMagnitude > 1f) move.Normalize();

            float speed = walk ? walkSpeed : runSpeed;
            if (move.sqrMagnitude > 0.01f)
            {
                var target = Quaternion.LookRotation(move, Vector3.up);
                transform.rotation = Quaternion.RotateTowards(transform.rotation, target, turnSpeed * Time.deltaTime);
            }

            if (_cc.isGrounded && _verticalVelocity < 0f) _verticalVelocity = -2f;
            _verticalVelocity += gravity * Time.deltaTime;

            _cc.Move((move * speed + Vector3.up * _verticalVelocity) * Time.deltaTime);

            if (_animator != null && _animator.runtimeAnimatorController != null)
            {
                float animSpeed = move.sqrMagnitude > 0.01f ? (walk ? 0.5f : 1f) * Mathf.Clamp01(move.magnitude) : 0f;
                _animator.SetFloat(SpeedId, animSpeed, 0.08f, Time.deltaTime);
            }
        }

        void ReadAttacks()
        {
            if (_animator == null || _animator.runtimeAnimatorController == null || IsAttacking) return;
            bool attack = false, attackAlt = false;
#if ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            if (mouse != null && Cursor.lockState == CursorLockMode.Locked) // the first click only captures the mouse
            {
                attack = mouse.leftButton.wasPressedThisFrame;
                attackAlt = mouse.rightButton.wasPressedThisFrame;
            }
            var pad = Gamepad.current;
            if (pad != null)
            {
                attack |= pad.buttonWest.wasPressedThisFrame;
                attackAlt |= pad.buttonNorth.wasPressedThisFrame;
            }
#else
            if (Cursor.lockState == CursorLockMode.Locked)
            {
                attack = Input.GetMouseButtonDown(0);
                attackAlt = Input.GetMouseButtonDown(1);
            }
#endif
            if (attack && HasParameter(AttackId)) _animator.SetTrigger(AttackId);
            else if (attackAlt && HasParameter(AttackAltId)) _animator.SetTrigger(AttackAltId);
        }

        bool HasParameter(int id)
        {
            foreach (var p in _animator.parameters)
                if (p.nameHash == id) return true;
            return false;
        }

        static Vector2 ReadMove(out bool walk)
        {
            walk = false;
            Vector2 v = Vector2.zero;
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) v.y += 1f;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) v.y -= 1f;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) v.x += 1f;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) v.x -= 1f;
                walk = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
            }
            var pad = Gamepad.current;
            if (pad != null && pad.leftStick.ReadValue().magnitude > 0.25f) v = pad.leftStick.ReadValue(); // deadzone against drift
#else
            v = new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
            walk = Input.GetKey(KeyCode.LeftShift);
#endif
            return v;
        }
    }
}
