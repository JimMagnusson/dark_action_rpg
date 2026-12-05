using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Generates the three shared textures of the pipeline:
    ///  - RampAtlas.png  : 4 x 16, row = material, column = light band (dark -> light)
    ///  - BlueNoise64.png: 64 x 64 tiling blue noise (void-and-cluster)
    ///  - Grunge256.png  : 256 x 256 tiling crack / grime pattern
    /// </summary>
    public static class DitherTextureGenerator
    {
        public const string Folder = "Assets/DitherPipeline/Textures";
        public const string RampPath = Folder + "/RampAtlas.png";
        public const string NoisePath = Folder + "/BlueNoise64.png";
        public const string GrungePath = Folder + "/Grunge256.png";

        // Ramp rows. Band 0 is shared so all shadows unify. Edit and re-run to change the whole game's palette.
        public static readonly (string name, string[] hex)[] Rows =
        {
            ("Armour (teal)",      new[] { "#24292A", "#2F6E73", "#4FA3A8", "#ECCBC4" }), // 0
            ("Cloak (olive)",      new[] { "#24292A", "#4E5530", "#8A8B45", "#C9B98A" }), // 1
            ("Bone",               new[] { "#24292A", "#6B6256", "#B9AC94", "#EFE6D2" }), // 2
            ("Skin",               new[] { "#24292A", "#6E4A45", "#B07F6E", "#E7C2A8" }), // 3
            ("Leather",            new[] { "#24292A", "#4A3328", "#7A5638", "#B88E62" }), // 4
            ("Steel (dull)",       new[] { "#24292A", "#4D5459", "#8C9396", "#DCDCD2" }), // 5
            ("Fur / pale cloth",   new[] { "#24292A", "#6F6A5E", "#ADA690", "#E8E0C8" }), // 6
            ("Blood red",          new[] { "#24292A", "#5E2424", "#9B3B2E", "#D9826A" }), // 7
            ("Stone",              new[] { "#24292A", "#3E4140", "#6C6E66", "#A3A293" }), // 8
            ("Ground",             new[] { "#24292A", "#383A2E", "#5C5E45", "#8F8C6A" }), // 9
            ("Wood",               new[] { "#24292A", "#4B3A2A", "#7B6243", "#B59B72" }), // 10
            ("Gold / brass",       new[] { "#24292A", "#6A4A22", "#B0823A", "#EBD08C" }), // 11
            ("Armour rusted",      new[] { "#24292A", "#5A3426", "#9A5A34", "#D9A77A" }), // 12
            ("Armour bronze elite",new[] { "#24292A", "#5C4524", "#A47C3C", "#F0D9A0" }), // 13
            ("Grey test ramp",     new[] { "#24292A", "#555555", "#999999", "#E0E0E0" }), // 14
            ("Ember / emissive",   new[] { "#3A2A22", "#9B3B2E", "#E08A3C", "#F8E3A0" }), // 15
        };

        // Sky behind the scene: a little lighter than band 0, so dark silhouettes read against it.
        public const string DefaultSky = "#3A403E";

        public const string PaletteFolder = Folder + "/Palettes";
        public const string PaletteSetPath = "Assets/DitherPipeline/Resources/DitherPaletteSet.asset";

        // ---- Runtime palette presets (same 16-row layout as Rows above).
        // Each preset: shared darkest band, a fallback ramp for rows it doesn't override, and per-row overrides (bands 1-3).
        class Preset
        {
            public string name, dark, background;
            public string[] fallback;
            public Dictionary<int, string[]> rows = new Dictionary<int, string[]>();
            public string[][] full; // used instead when set (Vermis = the material default)
        }

        static Preset[] Presets => new[]
        {
            new Preset { name = "Vermis (default)", background = DefaultSky, full = Array.ConvertAll(Rows, r => r.hex) },

            // Poster look: teal armour, olive cloak, rust reds, blue ruins, pale paper.
            new Preset { name = "Traqueur (poster)", dark = "#263033", background = "#E8D5B0",
                fallback = new[] { "#8C8474", "#BBAF98", "#E6D6B8" },
                rows = {
                    [0] = new[] { "#2D6B80", "#52A8BC", "#F0C8C0" }, [1] = new[] { "#6E6A2C", "#9DA24C", "#D8C99A" },
                    [2] = new[] { "#8C7F68", "#C9B898", "#F2E6CC" }, [3] = new[] { "#8A4A36", "#C8724C", "#EEB08C" },
                    [4] = new[] { "#7A3A24", "#C2532F", "#EE8A5C" }, [5] = new[] { "#46677A", "#7FA3B2", "#E2D8C8" },
                    [6] = new[] { "#7E7650", "#B8AE7E", "#EADCB0" }, [7] = new[] { "#9A2E1E", "#E0452C", "#F58C64" },
                    [8] = new[] { "#3E6E92", "#6EA2C4", "#A8D0E0" }, [9] = new[] { "#8C8474", "#BBAF98", "#E6D6B8" },
                    [10] = new[] { "#6A4A2C", "#9E7648", "#D2AE7C" }, [11] = new[] { "#8A6A2A", "#C89A40", "#F0D490" },
                    [12] = new[] { "#7A3A24", "#C2532F", "#EE8A5C" }, [13] = new[] { "#7A5A2A", "#B8883E", "#F2D69A" },
                    [14] = new[] { "#6A6A66", "#A8A49C", "#E6E0D4" }, [15] = new[] { "#C2532F", "#EE8A5C", "#F8E0B0" },
                } },

            // Near-duotone: green-black and ochre, with red only for blood, ember and lit stone.
            new Preset { name = "Stench Champion (duotone)", dark = "#0E1511", background = "#22301F",
                fallback = new[] { "#24361F", "#7A6C32", "#C4AA58" },
                rows = {
                    [0] = new[] { "#24361F", "#6E6A38", "#BFA860" }, [2] = new[] { "#2E3A22", "#8C7A3C", "#D2B866" },
                    [7] = new[] { "#6E2418", "#C8462E", "#EE7048" }, [8] = new[] { "#1C2A1E", "#5A2A1C", "#B8432C" },
                    [9] = new[] { "#18241A", "#2E4428", "#6A6034" }, [13] = new[] { "#4A4426", "#9A8A44", "#D8C070" },
                    [15] = new[] { "#7A2A1C", "#D2553A", "#F2875C" },
                } },

            // Low-key: green-black world, colour only on important things (salmon knight, green face).
            new Preset { name = "Oggol (low-key)", dark = "#0D1311", background = "#1E2E2B",
                fallback = new[] { "#1E2C29", "#3C5953", "#7AA095" },
                rows = {
                    [0] = new[] { "#5A4632", "#B08466", "#E8B496" }, [1] = new[] { "#4E4A2A", "#8E8A52", "#C9BC8C" },
                    [2] = new[] { "#4A4A30", "#8E8E5A", "#D0CC98" }, [3] = new[] { "#3E5A30", "#7E9E52", "#C6D88E" },
                    [5] = new[] { "#4A4A32", "#8A8256", "#C8BA88" }, [6] = new[] { "#5A4A36", "#A88A6A", "#E2BC9C" },
                    [7] = new[] { "#5A2A22", "#A84A36", "#E08A6A" }, [8] = new[] { "#1A2826", "#33504A", "#6E968A" },
                    [9] = new[] { "#16221F", "#2C4440", "#5E8478" }, [15] = new[] { "#4E6A2E", "#9AB45A", "#E0E89A" },
                } },

            // Murky sepia cave.
            new Preset { name = "Cave husk (sepia)", dark = "#0B0908", background = "#2A221C",
                fallback = new[] { "#2E241E", "#6A5646", "#B49C84" },
                rows = {
                    [0] = new[] { "#2A2A26", "#5E5A50", "#A8A08C" }, [2] = new[] { "#3A3026", "#7E6C58", "#CDB89C" },
                    [3] = new[] { "#3A2620", "#7A5040", "#C08E74" }, [7] = new[] { "#3E1612", "#7A2A1E", "#B8503A" },
                    [8] = new[] { "#221C18", "#4A3E34", "#8A7864" }, [9] = new[] { "#1A1512", "#3A3028", "#6E5E4E" },
                    [15] = new[] { "#5A2A12", "#B0602A", "#F0B060" },
                } },

            new Preset { name = "Grey (values only)", dark = "#202020", background = "#3A3A3A",
                fallback = new[] { "#555555", "#999999", "#E0E0E0" } },
        };

        /// <summary>Rebuilds noise, grunge and dither patterns. Palettes and the ramp atlas are left alone
        /// (they may have been edited in the Palette Editor); use Reset Palettes To Defaults for those.</summary>
        [MenuItem("Tools/Dither Pipeline/Regenerate Textures (keeps palettes)")]
        public static void RegenerateAll() => GenerateAll(true);

        [MenuItem("Tools/Dither Pipeline/Reset Palettes To Defaults")]
        public static void ResetPalettes()
        {
            if (!EditorUtility.DisplayDialog("Reset palettes",
                    "Overwrite the ramp atlas and every built-in palette with the default colours from DitherTextureGenerator.cs? " +
                    "Edits made in the Palette Editor to these palettes are lost. Palettes you added yourself are kept.",
                    "Reset", "Cancel"))
                return;
            WriteRamp();
            WritePalettes(true);
            AssetDatabase.Refresh();
            WritePaletteSet(resetBuiltIns: true);
        }

        public static void GenerateAll(bool force)
        {
            Directory.CreateDirectory(Folder);
            if (!File.Exists(RampPath)) WriteRamp();
            if (force || !File.Exists(NoisePath)) WriteBlueNoise(64, 1.9f, 12345);
            if (force || !File.Exists(GrungePath)) WriteGrunge(256, 777);
            bool palettesWritten = WritePalettes(false); // never overwrite edited palettes
            bool patternsWritten = WritePatterns(force);
            AssetDatabase.Refresh();
            var existing = AssetDatabase.LoadAssetAtPath<DitherPaletteSet>(PaletteSetPath);
            if (palettesWritten || patternsWritten || existing == null || existing.patterns.Count == 0)
                WritePaletteSet();
        }

        // Create any missing textures when the editor loads, so the runtime palette switcher has data.
        [InitializeOnLoadMethod]
        static void EnsureGenerated()
        {
            EditorApplication.delayCall += () =>
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                if (!File.Exists(PaletteSetPath) || !File.Exists(RampPath) || !Directory.Exists(PatternFolder))
                    GenerateAll(false);
            };
        }

        static void WriteRamp() => Save(BuildAtlas(Array.ConvertAll(Rows, r => r.hex)), RampPath);

        static Texture2D BuildAtlas(string[][] hexRows)
        {
            int bands = hexRows[0].Length, rows = hexRows.Length;
            var tex = new Texture2D(bands, rows, TextureFormat.RGBA32, false);
            for (int r = 0; r < rows; r++)
                for (int b = 0; b < bands; b++)
                {
                    ColorUtility.TryParseHtmlString(hexRows[r][b], out var c);
                    tex.SetPixel(b, rows - 1 - r, c); // row 0 at the top of the image
                }
            return tex;
        }

        static string[][] ExpandPreset(Preset p)
        {
            if (p.full != null) return p.full;
            var result = new string[Rows.Length][];
            for (int r = 0; r < Rows.Length; r++)
            {
                var lit = p.rows.TryGetValue(r, out var o) ? o : p.fallback;
                result[r] = new[] { p.dark, lit[0], lit[1], lit[2] };
            }
            return result;
        }

        static string PalettePath(Preset p)
        {
            string safe = string.Concat(p.name.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_').Replace("(", "").Replace(")", "");
            return PaletteFolder + "/Palette_" + safe + ".png";
        }

        static bool WritePalettes(bool force)
        {
            Directory.CreateDirectory(PaletteFolder);
            bool any = false;
            foreach (var p in Presets)
            {
                string path = PalettePath(p);
                if (!force && File.Exists(path)) continue;
                Save(BuildAtlas(ExpandPreset(p)), path);
                any = true;
            }
            return any;
        }

        /// <summary>
        /// Updates the palette set without losing edits: existing entries (and palettes added in the Palette Editor)
        /// are kept; missing built-in presets are added. resetBuiltIns restores built-in names, files and sky colours.
        /// </summary>
        internal static void WritePaletteSet(bool resetBuiltIns = false)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PaletteSetPath));
            var set = AssetDatabase.LoadAssetAtPath<DitherPaletteSet>(PaletteSetPath);
            if (set == null)
            {
                set = ScriptableObject.CreateInstance<DitherPaletteSet>();
                AssetDatabase.CreateAsset(set, PaletteSetPath);
            }
            int insertAt = 0;
            foreach (var p in Presets)
            {
                ColorUtility.TryParseHtmlString(p.background, out var bg);
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(PalettePath(p));
                var entry = set.palettes.Find(e => e.ramp == tex && tex != null) ?? set.palettes.Find(e => e.name == p.name);
                if (entry == null)
                {
                    set.palettes.Insert(Mathf.Min(insertAt, set.palettes.Count),
                        new DitherPaletteSet.Entry { name = p.name, ramp = tex, background = bg });
                }
                else
                {
                    if (entry.ramp == null) entry.ramp = tex;
                    if (resetBuiltIns) { entry.name = p.name; entry.ramp = tex; entry.background = bg; }
                }
                insertAt++;
            }
            set.patterns.Clear();
            foreach (var p in Patterns(null))
                set.patterns.Add(new DitherPaletteSet.PatternEntry
                {
                    name = p.name,
                    texture = AssetDatabase.LoadAssetAtPath<Texture2D>(PatternFolder + "/" + p.file + ".png"),
                });
            EditorUtility.SetDirty(set);
            AssetDatabase.SaveAssets();
        }

        // Void-and-cluster (Ulichney 1993) on a torus.
        static float[] ComputeBlueNoise(int size, float sigma, int seed)
        {
            int n = size * size;
            var rng = new System.Random(seed);

            // Gaussian energy kernel with wrap-around offsets.
            var kernel = new float[n];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int dx = Math.Min(x, size - x), dy = Math.Min(y, size - y);
                    kernel[y * size + x] = Mathf.Exp(-(dx * dx + dy * dy) / (2f * sigma * sigma));
                }

            var pattern = new bool[n];
            var energy = new float[n];
            void Toggle(bool[] p, float[] e, int idx, bool on)
            {
                p[idx] = on;
                int px = idx % size, py = idx / size;
                float s = on ? 1f : -1f;
                for (int y = 0; y < size; y++)
                {
                    int ky = ((y - py) % size + size) % size;
                    for (int x = 0; x < size; x++)
                    {
                        int kx = ((x - px) % size + size) % size;
                        e[y * size + x] += s * kernel[ky * size + kx];
                    }
                }
            }
            int Tightest(bool[] p, float[] e)
            {
                int best = -1; float v = float.MinValue;
                for (int i = 0; i < n; i++) if (p[i] && e[i] > v) { v = e[i]; best = i; }
                return best;
            }
            int Largest(bool[] p, float[] e)
            {
                int best = -1; float v = float.MaxValue;
                for (int i = 0; i < n; i++) if (!p[i] && e[i] < v) { v = e[i]; best = i; }
                return best;
            }

            // Initial random pattern, ~10% ones, then relax it into an evenly spread pattern.
            int ones = n / 10;
            for (int placed = 0; placed < ones;)
            {
                int i = rng.Next(n);
                if (!pattern[i]) { Toggle(pattern, energy, i, true); placed++; }
            }
            for (int iter = 0; iter < n * 4; iter++)
            {
                int c = Tightest(pattern, energy);
                Toggle(pattern, energy, c, false);
                int v = Largest(pattern, energy);
                Toggle(pattern, energy, v, true);
                if (v == c) break;
            }

            var rank = new int[n];
            var proto = (bool[])pattern.Clone();
            var protoE = (float[])energy.Clone();

            // Phase 1: remove ones from the tightest clusters, ranking down.
            var p1 = (bool[])proto.Clone(); var e1 = (float[])protoE.Clone();
            for (int r = ones - 1; r >= 0; r--)
            {
                int c = Tightest(p1, e1);
                Toggle(p1, e1, c, false);
                rank[c] = r;
            }
            // Phase 2 + 3: fill the largest voids, ranking up.
            var p2 = (bool[])proto.Clone(); var e2 = (float[])protoE.Clone();
            for (int r = ones; r < n; r++)
            {
                int v = Largest(p2, e2);
                Toggle(p2, e2, v, true);
                rank[v] = r;
            }

            var values = new float[n];
            for (int i = 0; i < n; i++) values[i] = (rank[i] + 0.5f) / n;
            return values;
        }

        static void WriteBlueNoise(int size, float sigma, int seed) =>
            Save(ThresholdTexture(ComputeBlueNoise(size, sigma, seed), size), NoisePath);

        static Texture2D ThresholdTexture(float[] values, int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            for (int i = 0; i < values.Length; i++)
                tex.SetPixel(i % size, i / size, new Color(values[i], values[i], values[i], 1f));
            return tex;
        }

        // ---- Dither threshold patterns (switch at runtime with N).
        // Each is a tiling threshold map whose values are rank-equalised to an even 0-1 spread,
        // so every pattern gives the same overall tone; only the shape of the grain changes.

        public const string PatternFolder = Folder + "/Patterns";

        static (string name, string file, int size, Func<int, int, float> spot)[] Patterns(float[] blue64)
        {
            // Clustered dot screen at 45 degrees: dots grow from cell centres, touch at 50%, then become holes.
            Func<int, int, float> Dots(int period) => (x, y) =>
            {
                float u = 2f * Mathf.PI * (x + y + 1f) / period, v = 2f * Mathf.PI * (x - y) / period;
                return (Mathf.Cos(u) + Mathf.Cos(v)) * 0.5f;
            };
            float Bayer(int x, int y, int n)
            {
                // Standard recursive Bayer matrix: lowest coordinate bits are the most significant.
                int value = 0;
                for (int bit = 1; bit < n; bit <<= 1)
                {
                    int xb = (x & bit) != 0 ? 1 : 0, yb = (y & bit) != 0 ? 1 : 0;
                    value = value * 4 + 2 * (xb ^ yb) + yb;
                }
                return value;
            }

            return new (string, string, int, Func<int, int, float>)[]
            {
                ("Blue noise (stochastic)", "Pattern_BlueNoise", 64, (x, y) => blue64[y * 64 + x]),
                ("Halftone dots (fine)",    "Pattern_HalftoneFine", 4, Dots(4)),
                ("Halftone dots (coarse)",  "Pattern_HalftoneCoarse", 8, Dots(8)),
                // Halftone with blue noise mixed in: dots with ragged, inky edges like cheap print.
                ("Grainy halftone (print)", "Pattern_HalftoneGrainy", 64, (x, y) => Dots(8)(x, y) + 0.9f * (blue64[y * 64 + x] - 0.5f)),
                // Horizontal line screen; the Bayer term decides which pixels of a line fill in first.
                ("Line screen",             "Pattern_Lines", 4, (x, y) => Mathf.Cos(2f * Mathf.PI * y / 4f) + 0.05f * Bayer(x, 0, 4) / 16f),
                ("Bayer 8x8 (ordered)",     "Pattern_Bayer8", 8, (x, y) => Bayer(x, y, 8)),
            };
        }

        static bool WritePatterns(bool force)
        {
            Directory.CreateDirectory(PatternFolder);
            float[] blue = null;
            bool any = false;
            foreach (var p in Patterns(null))
            {
                string path = PatternFolder + "/" + p.file + ".png";
                if (!force && File.Exists(path)) continue;
                if (blue == null) blue = ComputeBlueNoise(64, 1.9f, 12345);
                var real = Array.Find(Patterns(blue), q => q.file == p.file);
                Save(ThresholdTexture(RankEqualise(real.size, real.spot), real.size), path);
                any = true;
            }
            return any;
        }

        static float[] RankEqualise(int size, Func<int, int, float> spot)
        {
            int n = size * size;
            var keys = new float[n];
            var order = new int[n];
            for (int i = 0; i < n; i++)
            {
                // Tiny index-based tie-break keeps the result deterministic for symmetric spot functions.
                keys[i] = spot(i % size, i / size) + i * 1e-6f;
                order[i] = i;
            }
            Array.Sort(keys, order);
            var values = new float[n];
            for (int r = 0; r < n; r++) values[order[r]] = (r + 0.5f) / n;
            return values;
        }

        // Tiling cracks (Worley F2-F1 edges) plus blotchy grime (value-noise fBm). White = dirt/crack.
        static void WriteGrunge(int size, int seed)
        {
            var rng = new System.Random(seed);
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);

            Vector2[,] Cells(int count)
            {
                var pts = new Vector2[count, count];
                for (int y = 0; y < count; y++)
                    for (int x = 0; x < count; x++)
                        pts[x, y] = new Vector2((float)rng.NextDouble(), (float)rng.NextDouble());
                return pts;
            }
            float[,] Lattice(int count)
            {
                var v = new float[count, count];
                for (int y = 0; y < count; y++)
                    for (int x = 0; x < count; x++)
                        v[x, y] = (float)rng.NextDouble();
                return v;
            }

            var cellsA = Cells(5);
            var cellsB = Cells(12);
            var lat = new[] { Lattice(4), Lattice(8), Lattice(16), Lattice(32) };

            float CrackEdge(Vector2[,] cells, int count, float u, float v, float width)
            {
                float px = u * count, py = v * count;
                int cx = Mathf.FloorToInt(px), cy = Mathf.FloorToInt(py);
                float f1 = float.MaxValue, f2 = float.MaxValue;
                for (int oy = -1; oy <= 1; oy++)
                    for (int ox = -1; ox <= 1; ox++)
                    {
                        int gx = cx + ox, gy = cy + oy;
                        var jitter = cells[((gx % count) + count) % count, ((gy % count) + count) % count];
                        float dx = gx + jitter.x - px, dy = gy + jitter.y - py;
                        float d = Mathf.Sqrt(dx * dx + dy * dy);
                        if (d < f1) { f2 = f1; f1 = d; } else if (d < f2) f2 = d;
                    }
                return 1f - Mathf.SmoothStep(0f, width, f2 - f1);
            }
            float ValueNoise(float[,] l, int count, float u, float v)
            {
                float px = u * count, py = v * count;
                int x0 = Mathf.FloorToInt(px), y0 = Mathf.FloorToInt(py);
                float fx = px - x0, fy = py - y0;
                fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
                float S(int x, int y) => l[((x % count) + count) % count, ((y % count) + count) % count];
                return Mathf.Lerp(Mathf.Lerp(S(x0, y0), S(x0 + 1, y0), fx), Mathf.Lerp(S(x0, y0 + 1), S(x0 + 1, y0 + 1), fx), fy);
            }

            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size, v = (y + 0.5f) / size;
                    float fbm = 0.5f * ValueNoise(lat[0], 4, u, v) + 0.25f * ValueNoise(lat[1], 8, u, v)
                              + 0.15f * ValueNoise(lat[2], 16, u, v) + 0.1f * ValueNoise(lat[3], 32, u, v);
                    // Warp crack coordinates a little so they wander instead of looking like cells.
                    float wu = u + (ValueNoise(lat[2], 16, u, v) - 0.5f) * 0.03f;
                    float wv = v + (ValueNoise(lat[1], 8, v, u) - 0.5f) * 0.03f;
                    float cracks = Mathf.Max(CrackEdge(cellsA, 5, wu, wv, 0.06f) * 0.9f, CrackEdge(cellsB, 12, wu, wv, 0.05f) * 0.55f);
                    float blotch = Mathf.Clamp01((fbm - 0.45f) * 2.2f);
                    float g = Mathf.Clamp01(Mathf.Max(cracks * Mathf.Lerp(0.5f, 1f, fbm), blotch * 0.6f));
                    tex.SetPixel(x, y, new Color(g, g, g, 1f));
                }
            Save(tex, GrungePath);
        }

        static void Save(Texture2D tex, string path)
        {
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }
    }

    /// <summary>Import settings: ramp and noise must be point filtered, uncompressed, without mipmaps.</summary>
    public class DitherTextureImportSettings : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            var ti = (TextureImporter)assetImporter;
            string p = assetPath.Replace('\\', '/');

            if (p.StartsWith(DitherTextureGenerator.PatternFolder + "/"))
            {
                ti.textureType = TextureImporterType.Default;
                ti.filterMode = FilterMode.Point;
                ti.mipmapEnabled = false;
                ti.textureCompression = TextureImporterCompression.Uncompressed;
                ti.npotScale = TextureImporterNPOTScale.None;
                ti.alphaSource = TextureImporterAlphaSource.None;
                ti.sRGBTexture = false; // threshold data, not colour
                ti.wrapMode = TextureWrapMode.Repeat;
            }
            else if (p.StartsWith(DitherTextureGenerator.PaletteFolder + "/"))
            {
                ti.textureType = TextureImporterType.Default;
                ti.filterMode = FilterMode.Point;
                ti.mipmapEnabled = false;
                ti.textureCompression = TextureImporterCompression.Uncompressed;
                ti.npotScale = TextureImporterNPOTScale.None;
                ti.alphaSource = TextureImporterAlphaSource.None;
                ti.sRGBTexture = true;
                ti.wrapMode = TextureWrapMode.Clamp;
            }
            else if (p == DitherTextureGenerator.RampPath || p == DitherTextureGenerator.NoisePath)
            {
                ti.textureType = TextureImporterType.Default;
                ti.filterMode = FilterMode.Point;
                ti.mipmapEnabled = false;
                ti.textureCompression = TextureImporterCompression.Uncompressed;
                ti.npotScale = TextureImporterNPOTScale.None;
                ti.alphaSource = TextureImporterAlphaSource.None;
                ti.sRGBTexture = p == DitherTextureGenerator.RampPath; // colours: sRGB; noise: linear data
                ti.wrapMode = p == DitherTextureGenerator.RampPath ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
            }
            else if (p == DitherTextureGenerator.GrungePath)
            {
                ti.sRGBTexture = false;
                ti.wrapMode = TextureWrapMode.Repeat;
                ti.alphaSource = TextureImporterAlphaSource.None;
            }
            else if (p.StartsWith("Assets/DitherPipeline/Demon/"))
            {
                ti.maxTextureSize = 2048; // 4K source; detail is crushed by the dither anyway
                if (p.Contains("_AO.") || p.Contains("_Metallic.")) ti.sRGBTexture = false; // masks are linear data
            }
            else if (p.StartsWith("Assets/DitherPipeline/Knight/") &&
                     (p.EndsWith("Metallic.png") || p.EndsWith("AO.png") || p.EndsWith("Roughness.png")))
            {
                ti.sRGBTexture = false; // masks are linear data
            }
        }
    }
}
