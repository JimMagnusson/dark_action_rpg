using DitherPipeline.World;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Tools > Dither Pipeline > World > World Map
    /// Top-down view of the procedural world for any seed, drawn straight from the field functions.
    /// Drag to pan, scroll to zoom, click to inspect a point. Zoom in below ~1.5 m/px to see the scatter.
    /// </summary>
    public class WorldMapWindow : EditorWindow
    {
        WorldGenSettings _settings;
        Vector2 _center;
        float _mpp = 4f;
        int _size = 512;
        WorldMapMode _mode;
        int _layer;
        Texture2D _tex;
        bool _dirty = true;
        string _info = "";
        Vector2 _dragStart;
        bool _dragging;
        double _renderMs;

        [MenuItem("Tools/Dither Pipeline/World/World Map")]
        public static void Open()
        {
            var w = GetWindow<WorldMapWindow>("World Map");
            w.minSize = new Vector2(560, 680);
        }

        void OnEnable()
        {
            if (_settings == null) _settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(WorldSetup.SettingsPath);
            if (_settings != null)
            {
                var spawn = new WorldSites(_settings).Spawn;
                _center = new Vector2(spawn.center.x, spawn.center.y);
            }
        }

        void OnDisable()
        {
            if (_tex != null) DestroyImmediate(_tex);
        }

        void OnGUI()
        {
            EditorGUI.BeginChangeCheck();
            _settings = (WorldGenSettings)EditorGUILayout.ObjectField("Settings", _settings, typeof(WorldGenSettings), false);
            if (_settings == null)
            {
                EditorGUILayout.HelpBox("Assign a WorldGenSettings asset (Tools > Dither Pipeline > World > Create Procedural World Scene makes one).", MessageType.Info);
                return;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                _settings.seed = EditorGUILayout.IntField("Seed", _settings.seed);
                if (GUILayout.Button("Random", GUILayout.Width(70))) _settings.seed = UnityEngine.Random.Range(1, int.MaxValue);
            }
            _mode = (WorldMapMode)EditorGUILayout.EnumPopup("Mode", _mode);
            if (_mode == WorldMapMode.LayerDensity && _settings.layers.Count > 0)
            {
                var names = new string[_settings.layers.Count];
                for (int i = 0; i < names.Length; i++) names[i] = _settings.layers[i].name;
                _layer = EditorGUILayout.Popup("Layer", _layer, names);
            }
            _mpp = EditorGUILayout.Slider("Metres / pixel", _mpp, 0.25f, 32f);
            _size = EditorGUILayout.IntPopup("Resolution", _size, new[] { "256", "512", "768" }, new[] { 256, 512, 768 });
            _center = EditorGUILayout.Vector2Field("Centre (world XZ)", _center);
            if (EditorGUI.EndChangeCheck())
            {
                EditorUtility.SetDirty(_settings);
                _dirty = true;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Go to spawn"))
                {
                    var s = new WorldSites(_settings).Spawn;
                    _center = new Vector2(s.center.x, s.center.y);
                    _dirty = true;
                }
                if (GUILayout.Button("Re-render")) _dirty = true;
                if (GUILayout.Button("Save PNG"))
                {
                    string path = EditorUtility.SaveFilePanel("Save map", "", $"world_{_settings.seed}_{_mode}.png", "png");
                    if (!string.IsNullOrEmpty(path) && _tex != null) System.IO.File.WriteAllBytes(path, _tex.EncodeToPNG());
                }
            }

            if (_dirty && Event.current.type == EventType.Layout)
            {
                _dirty = false;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                _tex = WorldMapRenderer.Render(_settings, _center, _mpp, _size, _mode, _layer, _tex);
                _renderMs = sw.Elapsed.TotalMilliseconds;
            }

            float side = Mathf.Min(position.width - 12f, position.height - 230f);
            var rect = GUILayoutUtility.GetRect(side, side, GUILayout.ExpandWidth(false));
            if (_tex != null) GUI.DrawTexture(rect, _tex, ScaleMode.StretchToFill, false);
            HandleInput(rect);

            EditorGUILayout.LabelField($"Area {(_size * _mpp):0} m  ·  render {_renderMs:0} ms  ·  red rings = structure sites", EditorStyles.miniLabel);
            EditorGUILayout.HelpBox(string.IsNullOrEmpty(_info) ? "Click the map to inspect a point. Drag to pan, scroll to zoom." : _info, MessageType.None);
        }

        Vector2 ToWorld(Rect rect, Vector2 mouse)
        {
            Vector2 uv = new Vector2((mouse.x - rect.x) / rect.width, 1f - (mouse.y - rect.y) / rect.height);
            return _center + (uv - Vector2.one * 0.5f) * (_size * _mpp);
        }

        void HandleInput(Rect rect)
        {
            var e = Event.current;
            if (!rect.Contains(e.mousePosition) && !_dragging) return;
            switch (e.type)
            {
                case EventType.MouseDown when e.button == 0:
                    _dragStart = e.mousePosition;
                    _dragging = true;
                    e.Use();
                    break;
                case EventType.MouseUp when _dragging:
                    _dragging = false;
                    var delta = e.mousePosition - _dragStart;
                    if (delta.magnitude < 3f) Inspect(ToWorld(rect, e.mousePosition));
                    else
                    {
                        _center -= new Vector2(delta.x, -delta.y) / rect.width * (_size * _mpp);
                        _dirty = true;
                    }
                    e.Use();
                    Repaint();
                    break;
                case EventType.ScrollWheel:
                    var before = ToWorld(rect, e.mousePosition);
                    _mpp = Mathf.Clamp(_mpp * (e.delta.y > 0 ? 1.25f : 0.8f), 0.25f, 32f);
                    var after = ToWorld(rect, e.mousePosition);
                    _center += before - after;
                    _dirty = true;
                    e.Use();
                    Repaint();
                    break;
            }
        }

        void Inspect(Vector2 world)
        {
            var sites = new WorldSites(_settings);
            var s = sites.SampleAt(new float2(world.x, world.y));
            var p = _settings.BuildParams();
            using (var near = sites.GetSitesNear(new float2(world.x, world.y), new float2(world.x, world.y), Unity.Collections.Allocator.Temp))
            {
                float slope = WorldFields.SlopeDegrees(WorldFields.Gradient(p, new float2(world.x, world.y), near));
                _info = $"({world.x:0.0}, {world.y:0.0})  height {s.height:0.00} m  slope {slope:0}°\n" +
                        $"water depth {s.waterDepth:0.00}  river {s.riverDist:0.0} m  path {s.pathDist:0.0} m\n" +
                        $"forest {s.forest:0.00}  clearing {s.clearing:0.00}  grass {s.grass:0.00}  structure {s.structure:0.00}";
            }
        }
    }
}
