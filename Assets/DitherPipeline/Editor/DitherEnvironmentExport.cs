using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Exports the built "Environment" of the open scene (or DitherKnightTest in batch mode) to JSON for the
    /// Godot port: every renderer (primitive type or custom mesh, world transform, material, collider, shadows),
    /// the custom meshes' vertices and triangles, and the fire lights. Coordinates are Unity's (left-handed);
    /// the Godot side converts them.
    /// Batch: Unity.exe -batchmode -projectPath ... -executeMethod DitherPipeline.Editor.DitherEnvironmentExport.Batch -exportPath out.json -quit
    /// </summary>
    public static class DitherEnvironmentExport
    {
        [MenuItem("Tools/Dither Pipeline/Export Environment For Godot")]
        public static void Menu()
        {
            string path = EditorUtility.SaveFilePanel("Export environment", "", "environment_unity.json", "json");
            if (!string.IsNullOrEmpty(path)) Export(path);
        }

        public static void Batch()
        {
            var args = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(args, "-exportPath");
            string path = i >= 0 && i + 1 < args.Length ? args[i + 1] : "environment_unity.json";
            EditorSceneManager.OpenScene("Assets/DitherPipeline/DitherKnightTest.unity");
            Export(path);
        }

        static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        static string V(Vector3 v) => $"[{F(v.x)},{F(v.y)},{F(v.z)}]";
        static string Q(Quaternion q) => $"[{F(q.x)},{F(q.y)},{F(q.z)},{F(q.w)}]";

        public static void Export(string path)
        {
            var env = GameObject.Find("Environment");
            if (env == null) { Debug.LogError("[DitherPipeline] No 'Environment' object in the open scene."); return; }

            var renderers = env.GetComponentsInChildren<MeshRenderer>(true);
            var index = new Dictionary<GameObject, int>();
            var meshes = new Dictionary<string, Mesh>();
            var sb = new StringBuilder();
            sb.Append("{\n\"objects\": [\n");
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                var mf = r.GetComponent<MeshFilter>();
                var mesh = mf != null ? mf.sharedMesh : null;
                string meshName = mesh != null ? mesh.name : "";
                string type = meshName switch { "Cube" => "box", "Cylinder" => "cylinder", "Sphere" => "sphere", _ => "mesh" };
                if (type == "mesh" && mesh != null) meshes[meshName] = mesh;
                var col = r.GetComponent<Collider>();
                string collider = col == null || !col.enabled ? "none" : col is MeshCollider ? "mesh" : col is BoxCollider ? "box" : col is SphereCollider ? "sphere" : "cylinder";
                var t = r.transform;
                index[r.gameObject] = i;
                sb.Append($"{{\"name\":\"{r.name}\",\"type\":\"{type}\",\"mesh\":\"{meshName}\",\"material\":\"{(r.sharedMaterial != null ? r.sharedMaterial.name : "")}\"," +
                          $"\"pos\":{V(t.position)},\"rot\":{Q(t.rotation)},\"scale\":{V(t.lossyScale)},\"collider\":\"{collider}\"," +
                          $"\"shadows\":{(r.shadowCastingMode != ShadowCastingMode.Off ? "true" : "false")},\"active\":{(r.gameObject.activeInHierarchy ? "true" : "false")}}}");
                sb.Append(i < renderers.Length - 1 ? ",\n" : "\n");
            }
            sb.Append("],\n\"meshes\": {\n");
            int m = 0;
            foreach (var kv in meshes)
            {
                var verts = kv.Value.vertices;
                var tris = kv.Value.triangles;
                sb.Append($"\"{kv.Key}\": {{\"vertices\": [");
                sb.Append(string.Join(",", verts.Select(v => $"{F(v.x)},{F(v.y)},{F(v.z)}")));
                sb.Append("], \"triangles\": [");
                sb.Append(string.Join(",", tris));
                sb.Append("]}");
                sb.Append(++m < meshes.Count ? ",\n" : "\n");
            }
            sb.Append("},\n\"lights\": [\n");
            var lights = env.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
            {
                var l = lights[i];
                var flicker = l.GetComponent<TorchFlicker>();
                var flames = flicker != null && flicker.flames != null
                    ? flicker.flames.Where(f => f != null && index.ContainsKey(f.gameObject)).Select(f => index[f.gameObject]).ToArray()
                    : new int[0];
                sb.Append($"{{\"type\":\"{l.type.ToString().ToLower()}\",\"pos\":{V(l.transform.position)},\"rot\":{Q(l.transform.rotation)}," +
                          $"\"range\":{F(l.range)},\"intensity\":{F(l.intensity)},\"color\":[{F(l.color.r)},{F(l.color.g)},{F(l.color.b)}]," +
                          $"\"spotAngle\":{F(l.spotAngle)},\"shadows\":{(l.shadows != LightShadows.None ? "true" : "false")}," +
                          $"\"flicker\":{(flicker != null ? $"{{\"base\":{F(flicker.baseIntensity)},\"amount\":{F(flicker.flicker)},\"steps\":{F(flicker.stepsPerSecond)},\"flames\":[{string.Join(",", flames)}]}}" : "null")}}}");
                sb.Append(i < lights.Length - 1 ? ",\n" : "\n");
            }
            sb.Append("]\n}\n");
            File.WriteAllText(path, sb.ToString());
            Debug.Log($"[DitherPipeline] Environment exported: {renderers.Length} objects, {meshes.Count} meshes, {lights.Length} lights -> {path}");
        }
    }
}
