using System;
using UnityEngine;

namespace DitherPipeline
{
    /// <summary>
    /// Moves props (sword, shield) onto other bones when Play starts, keeping their current world placement.
    /// The knight model hangs its sword on a hip bone and its shield on the chest; with Mixamo animation
    /// they need to follow the hands.
    /// </summary>
    public class WeaponAttach : MonoBehaviour
    {
        [Serializable]
        public class Attachment
        {
            public string objectName;
            public string boneName;
            public bool enabled = true;
        }

        public Attachment[] attachments =
        {
            new Attachment { objectName = "sword", boneName = "hand.R" },
            new Attachment { objectName = "shield", boneName = "forearm.L" },
        };

        void Awake()
        {
            var all = GetComponentsInChildren<Transform>(true);
            foreach (var a in attachments)
            {
                if (!a.enabled) continue;
                var obj = Array.Find(all, t => t.name == a.objectName);
                var bone = Array.Find(all, t => t.name == a.boneName);
                if (obj == null || bone == null)
                {
                    Debug.LogWarning($"[WeaponAttach] '{a.objectName}' or '{a.boneName}' not found on {name}.");
                    continue;
                }
                obj.SetParent(bone, true); // keep world pose (Awake runs before the first animated frame)
            }
        }
    }
}
