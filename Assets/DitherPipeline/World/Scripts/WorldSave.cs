using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DitherPipeline.World
{
    [Serializable]
    public class PlacedObjectData
    {
        public int prefab;
        public Vector3 position; // world space (not floating-origin space)
        public Quaternion rotation;
    }

    /// <summary>
    /// The only thing the world stores: what the player changed. Removed scatter instances by id,
    /// and placed objects. Everything else is regenerated from the seed.
    /// </summary>
    [Serializable]
    public class WorldSaveData
    {
        public int seed;
        public List<long> removed = new List<long>();
        public List<PlacedObjectData> placed = new List<PlacedObjectData>();
    }

    public class WorldSave
    {
        public WorldSaveData data = new WorldSaveData();
        readonly HashSet<ulong> _removed = new HashSet<ulong>();
        public bool Dirty { get; private set; }

        public string Path { get; }

        public WorldSave(WorldGenSettings settings)
        {
            string file = (string.IsNullOrEmpty(settings.saveFileName) ? "world_{seed}.json" : settings.saveFileName)
                .Replace("{seed}", settings.seed.ToString());
            Path = System.IO.Path.Combine(Application.persistentDataPath, file);
            data.seed = settings.seed;
        }

        public bool IsRemoved(ulong id) => _removed.Contains(id);

        public void Remove(ulong id)
        {
            if (_removed.Add(id)) { data.removed.Add((long)id); Dirty = true; }
        }

        public void Restore(ulong id)
        {
            if (_removed.Remove(id)) { data.removed.Remove((long)id); Dirty = true; }
        }

        public PlacedObjectData Place(int prefab, Vector3 worldPos, Quaternion rot)
        {
            var p = new PlacedObjectData { prefab = prefab, position = worldPos, rotation = rot };
            data.placed.Add(p);
            Dirty = true;
            return p;
        }

        public void Unplace(PlacedObjectData p)
        {
            if (data.placed.Remove(p)) Dirty = true;
        }

        public void Load()
        {
            _removed.Clear();
            if (!File.Exists(Path)) return;
            try
            {
                var loaded = JsonUtility.FromJson<WorldSaveData>(File.ReadAllText(Path));
                if (loaded == null || loaded.seed != data.seed) return;
                data = loaded;
                foreach (var id in data.removed) _removed.Add((ulong)id);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[World] Could not read save " + Path + ": " + e.Message);
            }
            Dirty = false;
        }

        public void Save()
        {
            try
            {
                File.WriteAllText(Path, JsonUtility.ToJson(data));
                Dirty = false;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[World] Could not write save " + Path + ": " + e.Message);
            }
        }

        public void Clear()
        {
            data.removed.Clear();
            data.placed.Clear();
            _removed.Clear();
            Dirty = true;
        }
    }

    /// <summary>Recentres the world on the player so coordinates stay small (float precision).</summary>
    public static class FloatingOrigin
    {
        /// <summary>Raised after every root object moved by -delta. Delta is in metres.</summary>
        public static event Action<Vector3> Shifted;

        public static void Raise(Vector3 delta) => Shifted?.Invoke(delta);
    }
}
