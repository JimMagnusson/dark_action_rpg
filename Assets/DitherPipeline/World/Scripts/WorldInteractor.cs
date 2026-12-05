using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace DitherPipeline.World
{
    /// <summary>
    /// Shows the "only player changes are stored" idea in play:
    /// F  remove the nearest tree / rock / grave in front of the player (saved by id, stays gone)
    /// G  place placeable prefab 0 in front of the player (saved)
    /// F5 save now, F8 forget all changes for this seed (takes effect on the next run).
    /// </summary>
    public class WorldInteractor : MonoBehaviour
    {
        public WorldStreamer world;
        public float reach = 2.5f;
        public int placePrefab = 0;

        void Start()
        {
            if (world == null) world = FindFirstObjectByType<WorldStreamer>();
        }

        void Update()
        {
            if (world == null || !world.Initialized) return;
            bool remove = false, place = false, save = false, reset = false;
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb == null) return;
            remove = kb.fKey.wasPressedThisFrame;
            place = kb.gKey.wasPressedThisFrame;
            save = kb.f5Key.wasPressedThisFrame;
            reset = kb.f8Key.wasPressedThisFrame;
#else
            remove = Input.GetKeyDown(KeyCode.F);
            place = Input.GetKeyDown(KeyCode.G);
            save = Input.GetKeyDown(KeyCode.F5);
            reset = Input.GetKeyDown(KeyCode.F8);
#endif
            Vector3 front = transform.position + transform.forward * (reach * 0.5f);
            if (remove && world.TryFindNearestInstance(front, reach, out var inst))
            {
                world.RemoveInstance(inst.id);
                Debug.Log($"[World] Removed {world.settings.layers[inst.layer].name} (id {inst.id}).");
            }
            if (place)
            {
                var pos = transform.position + transform.forward * 2f;
                pos.y = world.GroundHeightLocal(pos);
                if (world.PlaceObject(placePrefab, pos, Quaternion.Euler(0f, transform.eulerAngles.y, 0f)) == null)
                    Debug.Log("[World] Nothing to place: add prefabs to WorldGenSettings > Placeable Prefabs.");
            }
            if (save) { world.SaveNow(); Debug.Log("[World] Saved player changes to " + world.Save.Path); }
            if (reset) { world.Save.Clear(); world.SaveNow(); Debug.Log("[World] Cleared all player changes for this seed."); }
        }
    }
}
