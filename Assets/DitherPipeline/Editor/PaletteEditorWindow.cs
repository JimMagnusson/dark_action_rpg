using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Tools > Dither Pipeline > Palette Editor
    /// Edit the ramp palettes (rows = materials, columns = light bands from dark to light) with colour pickers.
    /// Changes show live in the Scene and Game views (also in Play mode); Save writes the palette PNG.
    /// </summary>
    public class PaletteEditorWindow : EditorWindow
    {
        static readonly int PaletteTexId = Shader.PropertyToID("_DitherPaletteTex");
        static readonly int PaletteSizeId = Shader.PropertyToID("_DitherPaletteSize");

        DitherPaletteSet _set;
        int _selected;
        Texture2D _work;              // editable copy of the selected palette (row 0 = top of the image)
        Color[,] _grid;               // [row, band]
        bool _dirty;
        bool _livePreview = true;
        Color[] _clipboardRow;
        Vector2 _scroll;
        string _renameBuffer = "";

        [MenuItem("Tools/Dither Pipeline/Palette Editor")]
        public static void Open()
        {
            var w = GetWindow<PaletteEditorWindow>("Palette Editor");
            w.minSize = new Vector2(430, 420);
        }

        void OnEnable()
        {
            _set = Resources.Load<DitherPaletteSet>("DitherPaletteSet");
            if (_set == null) _set = AssetDatabase.LoadAssetAtPath<DitherPaletteSet>(DitherTextureGenerator.PaletteSetPath);
            Load(Mathf.Clamp(_selected, 0, _set != null ? Mathf.Max(0, _set.palettes.Count - 1) : 0));
        }

        // Closing the window (not a script reload): offer to keep unsaved edits.
        void OnDestroy()
        {
            if (_dirty && _work != null && EditorUtility.DisplayDialog("Palette Editor", "Save changes to the palette before closing?", "Save", "Discard"))
                Save();
            if (_work != null) DestroyImmediate(_work);
            _work = null;
        }

        // Also runs on script reloads: only hand the palette back to the materials here.
        void OnDisable() => StopPreview();

        // ------------------------------------------------------------------ data
        static string[] RowNames
        {
            get
            {
                var names = new string[DitherTextureGenerator.Rows.Length];
                for (int i = 0; i < names.Length; i++) names[i] = DitherTextureGenerator.Rows[i].name;
                return names;
            }
        }

        DitherPaletteSet.Entry Current => _set != null && _selected >= 0 && _selected < _set.palettes.Count ? _set.palettes[_selected] : null;

        void Load(int index)
        {
            _selected = index;
            _dirty = false;
            var entry = Current;
            if (entry == null || entry.ramp == null) { _grid = null; return; }
            _renameBuffer = entry.name;

            // Read the PNG from disk: works whatever the import settings (the imported texture is not readable).
            string path = AssetDatabase.GetAssetPath(entry.ramp);
            var src = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            src.LoadImage(File.ReadAllBytes(path));
            int w = src.width, h = src.height;
            _grid = new Color[h, w];
            for (int r = 0; r < h; r++)
                for (int b = 0; b < w; b++)
                    _grid[r, b] = src.GetPixel(b, h - 1 - r);
            DestroyImmediate(src);
            RebuildWork();
        }

        int Rows => _grid.GetLength(0);
        int Bands => _grid.GetLength(1);

        void RebuildWork()
        {
            if (_work != null) DestroyImmediate(_work);
            _work = new Texture2D(Bands, Rows, TextureFormat.RGBA32, false) // sRGB, like the imported palettes
            {
                filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
            };
            PushToWork();
        }

        void PushToWork()
        {
            for (int r = 0; r < Rows; r++)
                for (int b = 0; b < Bands; b++)
                {
                    var c = _grid[r, b]; c.a = 1f;
                    _work.SetPixel(b, Rows - 1 - r, c);
                }
            _work.Apply(false);
            if (_livePreview) ApplyPreview();
        }

        void Changed()
        {
            _dirty = true;
            PushToWork();
        }

        // ------------------------------------------------------------------ live preview
        void ApplyPreview()
        {
            Shader.SetGlobalTexture(PaletteTexId, _work);
            Shader.SetGlobalVector(PaletteSizeId, new Vector4(_work.width, _work.height, 0, 0));
            var entry = Current;
            var cam = Camera.main;
            if (cam != null && entry != null && cam.GetComponent<PaletteSwitcher>() != null && cam.GetComponent<PaletteSwitcher>().applyBackground)
                cam.backgroundColor = entry.background;
            SceneView.RepaintAll();
            InternalEditorUtility.RepaintAllViews();
        }

        void StopPreview()
        {
            if (EditorApplication.isPlaying)
            {
                // Hand the palette back to the runtime switcher (press P to refresh) – reapply the saved asset meanwhile.
                var entry = Current;
                if (entry != null && entry.ramp != null)
                {
                    Shader.SetGlobalTexture(PaletteTexId, entry.ramp);
                    Shader.SetGlobalVector(PaletteSizeId, new Vector4(entry.ramp.width, entry.ramp.height, 0, 0));
                }
            }
            else
            {
                Shader.SetGlobalVector(PaletteSizeId, Vector4.zero); // edit mode: back to each material's own ramp
            }
            SceneView.RepaintAll();
            InternalEditorUtility.RepaintAllViews();
        }

        // ------------------------------------------------------------------ save / palette management
        void Save()
        {
            var entry = Current;
            if (entry == null || entry.ramp == null || _work == null) return;
            string path = AssetDatabase.GetAssetPath(entry.ramp);
            File.WriteAllBytes(path, _work.EncodeToPNG());
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            entry.ramp = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            EditorUtility.SetDirty(_set);
            AssetDatabase.SaveAssets();
            _dirty = false;
            if (_livePreview) ApplyPreview();
        }

        void SaveAsMaterialDefault()
        {
            // The materials' own ramp (used in edit mode when no palette is previewed, and by the preview renderer).
            File.WriteAllBytes(DitherTextureGenerator.RampPath, _work.EncodeToPNG());
            AssetDatabase.ImportAsset(DitherTextureGenerator.RampPath, ImportAssetOptions.ForceUpdate);
            Debug.Log("[DitherPipeline] Palette written to the materials' default ramp atlas: " + DitherTextureGenerator.RampPath);
        }

        void Duplicate()
        {
            var entry = Current;
            if (entry == null) return;
            string baseName = entry.name + " copy";
            string file = DitherTextureGenerator.PaletteFolder + "/Palette_" + Safe(baseName) + ".png";
            file = AssetDatabase.GenerateUniqueAssetPath(file);
            File.WriteAllBytes(file, _work.EncodeToPNG());
            AssetDatabase.ImportAsset(file, ImportAssetOptions.ForceUpdate);
            _set.palettes.Insert(_selected + 1, new DitherPaletteSet.Entry
            {
                name = baseName, ramp = AssetDatabase.LoadAssetAtPath<Texture2D>(file), background = entry.background,
            });
            EditorUtility.SetDirty(_set);
            AssetDatabase.SaveAssets();
            Load(_selected + 1);
        }

        void Delete()
        {
            var entry = Current;
            if (entry == null || _set.palettes.Count <= 1) return;
            if (!EditorUtility.DisplayDialog("Delete palette", $"Delete '{entry.name}' and its PNG? This cannot be undone.", "Delete", "Cancel"))
                return;
            string path = entry.ramp != null ? AssetDatabase.GetAssetPath(entry.ramp) : null;
            _set.palettes.RemoveAt(_selected);
            EditorUtility.SetDirty(_set);
            AssetDatabase.SaveAssets();
            if (!string.IsNullOrEmpty(path)) AssetDatabase.DeleteAsset(path);
            Load(Mathf.Clamp(_selected - 1, 0, _set.palettes.Count - 1));
        }

        static string Safe(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c.ToString(), "");
            return s.Replace(' ', '_').Replace("(", "").Replace(")", "");
        }

        void ResizeBands(int newBands)
        {
            newBands = Mathf.Clamp(newBands, 2, 8);
            if (newBands == Bands) return;
            var g = new Color[Rows, newBands];
            for (int r = 0; r < Rows; r++)
                for (int b = 0; b < newBands; b++)
                {
                    // Resample the existing ramp so the colours keep their dark -> light order.
                    float t = newBands == 1 ? 0 : b / (float)(newBands - 1) * (Bands - 1);
                    int i0 = Mathf.FloorToInt(t), i1 = Mathf.Min(i0 + 1, Bands - 1);
                    g[r, b] = b == 0 ? _grid[r, 0] : b == newBands - 1 ? _grid[r, Bands - 1] : Color.Lerp(_grid[r, i0], _grid[r, i1], t - i0);
                }
            _grid = g;
            RebuildWork();
            _dirty = true;
        }

        // ------------------------------------------------------------------ GUI
        void OnGUI()
        {
            if (_set == null || _set.palettes.Count == 0)
            {
                EditorGUILayout.HelpBox("No palette set found. Run Tools > Dither Pipeline > Regenerate Textures.", MessageType.Warning);
                return;
            }

            // Palette selection and management
            EditorGUILayout.BeginHorizontal();
            var names = new string[_set.palettes.Count];
            for (int i = 0; i < names.Length; i++) names[i] = _set.palettes[i].name;
            int sel = EditorGUILayout.Popup("Palette", _selected, names);
            if (sel != _selected)
            {
                if (!_dirty || EditorUtility.DisplayDialog("Palette Editor", "Discard unsaved changes?", "Discard", "Cancel")) Load(sel);
            }
            if (GUILayout.Button("Duplicate", GUILayout.Width(75))) Duplicate();
            using (new EditorGUI.DisabledScope(_set.palettes.Count <= 1))
                if (GUILayout.Button("Delete", GUILayout.Width(55))) Delete();
            EditorGUILayout.EndHorizontal();

            var entry = Current;
            if (entry == null || _grid == null)
            {
                EditorGUILayout.HelpBox("This palette has no texture.", MessageType.Warning);
                return;
            }

            EditorGUILayout.BeginHorizontal();
            _renameBuffer = EditorGUILayout.TextField("Name", _renameBuffer);
            using (new EditorGUI.DisabledScope(_renameBuffer == entry.name || string.IsNullOrWhiteSpace(_renameBuffer)))
                if (GUILayout.Button("Rename", GUILayout.Width(65)))
                {
                    entry.name = _renameBuffer.Trim();
                    EditorUtility.SetDirty(_set);
                    AssetDatabase.SaveAssets();
                }
            EditorGUILayout.EndHorizontal();

            EditorGUI.BeginChangeCheck();
            var bg = EditorGUILayout.ColorField(new GUIContent("Sky / background", "Camera background colour used with this palette."), entry.background, true, false, false);
            if (EditorGUI.EndChangeCheck())
            {
                entry.background = bg;
                EditorUtility.SetDirty(_set);
                if (_livePreview) ApplyPreview();
            }

            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            _livePreview = EditorGUILayout.ToggleLeft(new GUIContent("Live preview in Scene / Game view", "Show this palette on every RampLit material while editing."), _livePreview);
            if (EditorGUI.EndChangeCheck()) { if (_livePreview) ApplyPreview(); else StopPreview(); }
            GUILayout.FlexibleSpace();
            EditorGUILayout.LabelField($"Bands: {Bands}", GUILayout.Width(60));
            if (GUILayout.Button("-", GUILayout.Width(22))) ResizeBands(Bands - 1);
            if (GUILayout.Button("+", GUILayout.Width(22))) ResizeBands(Bands + 1);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("Rows are materials; bands go from shadow (left) to highlight (right).", EditorStyles.miniLabel);

            // Ramp grid
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            var rowNames = RowNames;
            for (int r = 0; r < Rows; r++)
            {
                EditorGUILayout.BeginHorizontal();
                string label = r < rowNames.Length ? $"{r,2}  {rowNames[r]}" : $"{r,2}";
                EditorGUILayout.LabelField(label, GUILayout.Width(150));
                for (int b = 0; b < Bands; b++)
                {
                    EditorGUI.BeginChangeCheck();
                    var c = EditorGUILayout.ColorField(GUIContent.none, _grid[r, b], false, false, false, GUILayout.Width(44));
                    if (EditorGUI.EndChangeCheck()) { _grid[r, b] = c; Changed(); }
                }
                GUILayout.Space(6);
                if (GUILayout.Button(new GUIContent("C", "Copy this row"), EditorStyles.miniButtonLeft, GUILayout.Width(20)))
                {
                    _clipboardRow = new Color[Bands];
                    for (int b = 0; b < Bands; b++) _clipboardRow[b] = _grid[r, b];
                }
                using (new EditorGUI.DisabledScope(_clipboardRow == null || _clipboardRow.Length != Bands))
                    if (GUILayout.Button(new GUIContent("P", "Paste the copied row"), EditorStyles.miniButtonMid, GUILayout.Width(20)))
                    {
                        for (int b = 0; b < Bands; b++) _grid[r, b] = _clipboardRow[b];
                        Changed();
                    }
                if (GUILayout.Button(new GUIContent("~", "Smooth: refill the middle bands as an even blend between the darkest and lightest"),
                        EditorStyles.miniButtonRight, GUILayout.Width(20)))
                {
                    for (int b = 1; b < Bands - 1; b++) _grid[r, b] = Color.Lerp(_grid[r, 0], _grid[r, Bands - 1], b / (float)(Bands - 1));
                    Changed();
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();

            // Whole-palette tools
            EditorGUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Share darkest band", "Copy row 0's darkest colour to every row, so all shadows match")))
            {
                for (int r = 1; r < Rows; r++) _grid[r, 0] = _grid[0, 0];
                Changed();
            }
            if (GUILayout.Button(new GUIContent("Darker", "Darken every colour a little")))
            {
                ScaleAll(0.92f);
            }
            if (GUILayout.Button(new GUIContent("Brighter", "Brighten every colour a little")))
            {
                ScaleAll(1.08f);
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(6);
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(!_dirty))
            {
                if (GUILayout.Button(_dirty ? "Save *" : "Save", GUILayout.Height(26))) Save();
                if (GUILayout.Button("Revert", GUILayout.Height(26), GUILayout.Width(70))) Load(_selected);
            }
            if (GUILayout.Button(new GUIContent("Use as material default", "Also write these colours to RampAtlas.png, the materials' own ramp " +
                                                 "(what you see in edit mode without live preview, and in preview renders)."), GUILayout.Height(26)))
                SaveAsMaterialDefault();
            EditorGUILayout.EndHorizontal();

            if (EditorApplication.isPlaying)
                EditorGUILayout.HelpBox("Play mode: edits show live. Pressing P switches palettes as usual; save first to keep edits.", MessageType.Info);
        }

        void ScaleAll(float k)
        {
            for (int r = 0; r < Rows; r++)
                for (int b = 0; b < Bands; b++)
                {
                    Color.RGBToHSV(_grid[r, b], out var h, out var s, out var v);
                    _grid[r, b] = Color.HSVToRGB(h, s, Mathf.Clamp01(v * k));
                }
            Changed();
        }
    }
}
