using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace DitherPipeline
{
    /// <summary>
    /// Plays an Animator at a limited frame rate (stop-motion look, 8-12 fps) by advancing it in steps.
    /// T toggles stepped / smooth for every SteppedAnimator in the scene at once.
    /// </summary>
    [RequireComponent(typeof(Animator))]
    public class SteppedAnimator : MonoBehaviour
    {
        public bool stepped = true;
        [Range(4f, 30f)] public float framesPerSecond = 12f;

        Animator _animator;
        float _accumulated;

        void Awake()
        {
            _animator = GetComponent<Animator>();
            // The standard look decides whether animation starts choppy, and at what frame rate.
            var p = DitherLookPreset.Standard;
            if (p != null) { stepped = p.choppyAnimation; framesPerSecond = p.animationFps; }
        }

        void Update()
        {
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null && Keyboard.current.tKey.wasPressedThisFrame) stepped = !stepped;
#else
            if (Input.GetKeyDown(KeyCode.T)) stepped = !stepped;
#endif
            float dt = Time.deltaTime;
            if (!stepped || dt <= 0f)
            {
                _animator.speed = 1f;
                _accumulated = 0f;
                return;
            }

            // Hold the pose (speed 0) until a step is due, then advance by all the time that has passed.
            _accumulated += dt;
            if (_accumulated >= 1f / framesPerSecond)
            {
                _animator.speed = _accumulated / dt;
                _accumulated = 0f;
            }
            else
            {
                _animator.speed = 0f;
            }
        }

        void OnDisable()
        {
            if (_animator != null) _animator.speed = 1f;
        }
    }
}
