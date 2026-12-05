using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace DitherPipeline
{
    /// <summary>
    /// Test keys for monster animations: J = Attack, K = Hit. Fires the trigger on every Animator
    /// in the scene that has a parameter with that name.
    /// </summary>
    public class MonsterAnimTester : MonoBehaviour
    {
        void Update()
        {
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb == null) return;
            if (kb.jKey.wasPressedThisFrame) Fire("Attack");
            if (kb.kKey.wasPressedThisFrame) Fire("Hit");
#else
            if (Input.GetKeyDown(KeyCode.J)) Fire("Attack");
            if (Input.GetKeyDown(KeyCode.K)) Fire("Hit");
#endif
        }

        static void Fire(string trigger)
        {
            foreach (var animator in FindObjectsByType<Animator>(FindObjectsSortMode.None))
            {
                if (animator.runtimeAnimatorController == null) continue;
                foreach (var p in animator.parameters)
                    if (p.type == AnimatorControllerParameterType.Trigger && p.name == trigger)
                        animator.SetTrigger(trigger);
            }
        }
    }
}
