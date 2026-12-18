using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using Newtonsoft.Json.Linq;

namespace DJMaxEditor.Preview
{
    internal enum RespectVSpriteBlendMode
    {
        Normal = 0,
        Additive = 1,
        Screen = 2
    }

    internal sealed class RespectVSpriteMask
    {
        public int Id;
        public string Name;
        public string File;
        public Bitmap Bitmap;
        public float X;
        public float Y;
        public float ScaleX = 1f;
        public float ScaleY = 1f;
        public float RotZ;
        public float W;
        public float H;
        public float PivotX = 0.5f;
        public float PivotY = 0.5f;
        public bool CustomRange;
        public int BackOrder;
        public int FrontOrder;

        public static RespectVSpriteMask Parse(
            JObject obj,
            string dir,
            Dictionary<string, Bitmap> cache)
        {
            if (obj == null) return null;
            string file = (string)obj["file"];
            if (string.IsNullOrWhiteSpace(file)) return null;

            Bitmap bmp = RespectVSpriteLayer.LoadCachedBitmap(dir, file, cache);
            if (bmp == null) return null;

            float w = RespectVSpriteLayer.ReadFloat(obj, "w", bmp.Width);
            float h = RespectVSpriteLayer.ReadFloat(obj, "h", bmp.Height);
            if (w <= 0.1f) w = bmp.Width;
            if (h <= 0.1f) h = bmp.Height;

            return new RespectVSpriteMask
            {
                Id = RespectVSpriteLayer.ReadInt(obj, "id", 0),
                Name = (string)obj["name"] ?? string.Empty,
                File = file,
                Bitmap = bmp,
                X = RespectVSpriteLayer.ReadFloat(obj, "x", 0f),
                Y = RespectVSpriteLayer.ReadFloat(obj, "y", 0f),
                ScaleX = RespectVSpriteLayer.ReadFloat(obj, "scaleX", 1f),
                ScaleY = RespectVSpriteLayer.ReadFloat(obj, "scaleY", 1f),
                RotZ = RespectVSpriteLayer.ReadFloat(obj, "rotZ", 0f),
                W = w,
                H = h,
                PivotX = RespectVSpriteLayer.ReadFloat(obj, "pivotX", 0.5f),
                PivotY = RespectVSpriteLayer.ReadFloat(obj, "pivotY", 0.5f),
                CustomRange = RespectVSpriteLayer.ReadBool(obj, "customRange", false),
                BackOrder = RespectVSpriteLayer.ReadInt(obj, "backOrder", 0),
                FrontOrder = RespectVSpriteLayer.ReadInt(obj, "frontOrder", 0)
            };
        }
    }

    internal sealed class RespectVSpriteLayer
    {
        public string Name;
        public string File;
        public Bitmap Bitmap;
        public float X;
        public float Y;
        public float ScaleX = 1f;
        public float ScaleY = 1f;
        public float RotZ;
        public bool FlipX;
        public bool FlipY;
        public int DrawMode; // 0 = Simple, 1 = Sliced (9-slice), 2 = Tiled
        public float BorderLeft;
        public float BorderBottom;
        public float BorderRight;
        public float BorderTop;
        public float W;
        public float H;
        public float PivotX = 0.5f;
        public float PivotY = 0.5f;
        public int Order;
        public float ColorR = 1f;
        public float ColorG = 1f;
        public float ColorB = 1f;
        public float Alpha = 1f;
        public RespectVSpriteBlendMode BlendMode = RespectVSpriteBlendMode.Normal;
        public int MaskInteraction; // 0 = None, 1 = VisibleInsideMask, 2 = VisibleOutsideMask
        public int[] MaskIds;
        public bool StretchFullHeight;

        public bool HasRgbTint => ColorR < 0.995f || ColorG < 0.995f || ColorB < 0.995f;

        public static RespectVSpriteLayer Parse(
            JObject obj,
            string dir,
            Dictionary<string, Bitmap> cache)
        {
            if (obj == null) return null;
            string file = (string)obj["file"];
            if (string.IsNullOrWhiteSpace(file)) return null;

            Bitmap bmp = LoadCachedBitmap(dir, file, cache);
            if (bmp == null) return null;

            float r = 1f, g = 1f, b = 1f, alpha = 1f;
            JArray colArr = obj["color"] as JArray;
            if (colArr != null && colArr.Count >= 4)
            {
                r = Clamp01((float)colArr[0]);
                g = Clamp01((float)colArr[1]);
                b = Clamp01((float)colArr[2]);
                alpha = Clamp01((float)colArr[3]);
            }

            float bl = 0f, bb = 0f, br = 0f, bt = 0f;
            JArray borderArr = obj["border"] as JArray;
            if (borderArr != null && borderArr.Count >= 4)
            {
                bl = Math.Max(0f, (float)borderArr[0]);
                bb = Math.Max(0f, (float)borderArr[1]);
                br = Math.Max(0f, (float)borderArr[2]);
                bt = Math.Max(0f, (float)borderArr[3]);
            }

            RespectVSpriteBlendMode blend = RespectVSpriteBlendMode.Normal;
            string blendStr = (string)obj["blend"];
            if (!string.IsNullOrEmpty(blendStr))
            {
                if (string.Equals(blendStr, "additive", StringComparison.OrdinalIgnoreCase))
                    blend = RespectVSpriteBlendMode.Additive;
                else if (string.Equals(blendStr, "screen", StringComparison.OrdinalIgnoreCase))
                    blend = RespectVSpriteBlendMode.Screen;
            }

            int[] maskIds = null;
            JArray maskArr = obj["maskIds"] as JArray;
            if (maskArr != null && maskArr.Count > 0)
            {
                maskIds = new int[maskArr.Count];
                for (int i = 0; i < maskArr.Count; i++)
                {
                    try { maskIds[i] = (int)maskArr[i]; }
                    catch { maskIds[i] = -1; }
                }
            }

            float w = ReadFloat(obj, "w", bmp.Width);
            float h = ReadFloat(obj, "h", bmp.Height);
            if (w <= 0.1f) w = bmp.Width;
            if (h <= 0.1f) h = bmp.Height;

            return new RespectVSpriteLayer
            {
                Name = (string)obj["name"] ?? string.Empty,
                File = file,
                Bitmap = bmp,
                X = ReadFloat(obj, "x", 0f),
                Y = ReadFloat(obj, "y", 0f),
                ScaleX = ReadFloat(obj, "scaleX", 1f),
                ScaleY = ReadFloat(obj, "scaleY", 1f),
                RotZ = ReadFloat(obj, "rotZ", 0f),
                FlipX = ReadBool(obj, "flipX", false),
                FlipY = ReadBool(obj, "flipY", false),
                DrawMode = ReadInt(obj, "drawMode", 0),
                BorderLeft = bl,
                BorderBottom = bb,
                BorderRight = br,
                BorderTop = bt,
                W = w,
                H = h,
                PivotX = ReadFloat(obj, "pivotX", 0.5f),
                PivotY = ReadFloat(obj, "pivotY", 0.5f),
                Order = ReadInt(obj, "order", 0),
                ColorR = r,
                ColorG = g,
                ColorB = b,
                Alpha = alpha,
                BlendMode = blend,
                MaskInteraction = ReadInt(obj, "maskInteraction", 0),
                MaskIds = maskIds
            };
        }

        private static float Clamp01(float v)
        {
            if (float.IsNaN(v) || v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }

        internal static Bitmap LoadCachedBitmap(
            string dir,
            string relFile,
            Dictionary<string, Bitmap> cache)
        {
            Bitmap existing;
            if (cache.TryGetValue(relFile, out existing))
            {
                return existing;
            }
            string fullPath;
            if (!Files.SafeChartPath.TryResolveContainedPath(dir, relFile, out fullPath))
            {
                cache[relFile] = null;
                return null;
            }
            Bitmap loaded = TechnikaStageTheme.LoadBitmapUnpinned(fullPath);
            cache[relFile] = loaded;
            return loaded;
        }

        internal static float ReadFloat(JObject obj, string key, float fallback)
        {
            JToken tok = obj[key];
            if (tok == null || tok.Type == JTokenType.Null) return fallback;
            try { return (float)tok; }
            catch { return fallback; }
        }

        internal static int ReadInt(JObject obj, string key, int fallback)
        {
            JToken tok = obj[key];
            if (tok == null || tok.Type == JTokenType.Null) return fallback;
            try { return (int)tok; }
            catch { return fallback; }
        }

        internal static bool ReadBool(JObject obj, string key, bool fallback)
        {
            JToken tok = obj[key];
            if (tok == null || tok.Type == JTokenType.Null) return fallback;
            try { return (bool)tok; }
            catch { return fallback; }
        }
    }

    internal sealed class RespectVGearButtonSlot
    {
        public RespectVSpriteLayer Normal;
        public RespectVSpriteLayer Hit;
        public RespectVSpriteLayer KeyPressBar;
        public readonly List<RespectVSpriteLayer> Decos = new List<RespectVSpriteLayer>();
    }

    internal sealed class RespectVGearModeLayout
    {
        public int ColumnCount;
        public RespectVSpriteLayer JudgmentLine;
        public readonly Dictionary<int, RespectVGearButtonSlot> Buttons =
            new Dictionary<int, RespectVGearButtonSlot>();
        public readonly List<RespectVSpriteLayer> UnderNoteLayers = new List<RespectVSpriteLayer>();
        public readonly List<RespectVSpriteLayer> OverNoteLayers = new List<RespectVSpriteLayer>();
        public readonly Dictionary<int, List<RespectVSpriteLayer>> HitColumnOverlays =
            new Dictionary<int, List<RespectVSpriteLayer>>();
    }

    /// <summary>
    /// Loaded DJMAX RESPECT V Gear skin with Unity 2D layout metadata and cached unpinned bitmaps.
    /// Coordinate convention: playable lanes span Unity X [-240..+240] (480px) and gear height spans
    /// Unity Y [-540..+540] (1080px, Y-up).
    /// </summary>
    internal sealed class RespectVGearSkin : IDisposable
    {
        private readonly Dictionary<string, Bitmap> _bitmaps =
            new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RespectVGearModeLayout> _modes =
            new Dictionary<string, RespectVGearModeLayout>(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        private RespectVGearSkin(string id, string displayName)
        {
            Id = id;
            DisplayName = displayName;
        }

        public string Id { get; }
        public string DisplayName { get; }
        public float LaneWidth { get; private set; } = 480f;
        public float JudgmentY { get; private set; } = -246f;
        public Color AccentColor { get; private set; } = Color.FromArgb(0x36, 0xD5, 0xFF);
        public RespectVSpriteLayer Bg { get; private set; }
        public RespectVSpriteLayer JudgmentLine { get; private set; }
        public RespectVSpriteLayer JudgmentShine { get; private set; }
        public readonly Dictionary<int, RespectVSpriteMask> Masks =
            new Dictionary<int, RespectVSpriteMask>();
        public float OuterMinX { get; private set; } = -260f;
        public float OuterMaxX { get; private set; } = 260f;

        public RespectVGearModeLayout GetModeLayout(int keyCount, int visualColumnCount = 0)
        {
            string key = ModeKey(keyCount);
            RespectVGearModeLayout layout;
            // When rendering a 6-column chart (e.g. DJMAX Respect V 8B with FX overlays)
            // on an 8-column gear (e.g. EZ2ON / Trilogy), prefer the 6B layout so buttons & beams match 6 lanes.
            if (keyCount == 8 && visualColumnCount > 0 && visualColumnCount <= 6)
            {
                if (_modes.TryGetValue("8B", out layout) && layout.ColumnCount <= 6) return layout;
                if (_modes.TryGetValue("6B", out layout)) return layout;
            }
            if (_modes.TryGetValue(key, out layout)) return layout;
            if (keyCount == 7)
            {
                if (_modes.TryGetValue("8B", out layout) && layout.ColumnCount >= 7) return layout;
                if (_modes.TryGetValue("6B", out layout)) return layout;
            }
            if (keyCount == 8 && _modes.TryGetValue("6B", out layout)) return layout;
            if (_modes.TryGetValue("4B", out layout)) return layout;
            foreach (var kv in _modes) return kv.Value;
            return null;
        }

        public static string ModeKey(int keyCount)
        {
            if (keyCount <= 4) return "4B";
            if (keyCount == 5) return "5B";
            if (keyCount == 6) return "6B";
            if (keyCount == 7) return "7B";
            return "8B";
        }

        public static RespectVGearSkin Load(RespectVSkinDescriptor descriptor)
        {
            if (descriptor == null || !descriptor.HasAssetDirectory) return null;
            string dir = descriptor.DirectoryPath;
            string manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath)) return null;

            RespectVGearSkin skin = null;
            try
            {
                JObject root = JObject.Parse(File.ReadAllText(manifestPath));
                skin = new RespectVGearSkin(descriptor.Id, descriptor.DisplayName);
                JToken lw = root["laneWidth"];
                if (lw != null && lw.Type != JTokenType.Null)
                {
                    skin.LaneWidth = Math.Max(240f, Math.Min(640f, (float)lw));
                    float half = skin.LaneWidth * 0.5f + 12f;
                    skin.OuterMinX = -half;
                    skin.OuterMaxX = half;
                }
                JToken jy = root["judgmentY"];
                if (jy != null && jy.Type != JTokenType.Null)
                {
                    skin.JudgmentY = Math.Max(-420f, Math.Min(-120f, (float)jy));
                }
                skin.AccentColor = TechnikaStageTheme.ParseHex(
                    (string)root["accentColor"], skin.AccentColor);

                skin.Bg = RespectVSpriteLayer.Parse(root["bg"] as JObject, dir, skin._bitmaps);
                if (skin.Bg != null && skin.Bg.DrawMode == 0 && skin.Bg.H * Math.Abs(skin.Bg.ScaleY) < 200f)
                {
                    // Legacy manifest fallback: gradient strip BGs (e.g. 502x10) without drawMode=1
                    // are stretched vertically to the full gear height in Unity.
                    skin.Bg.StretchFullHeight = true;
                }

                JArray masksArr = root["masks"] as JArray;
                if (masksArr != null)
                {
                    foreach (JToken mt in masksArr)
                    {
                        RespectVSpriteMask mask = RespectVSpriteMask.Parse(
                            mt as JObject, dir, skin._bitmaps);
                        if (mask != null)
                        {
                            skin.Masks[mask.Id] = mask;
                        }
                    }
                }

                skin.JudgmentLine = RespectVSpriteLayer.Parse(
                    root["judgmentLine"] as JObject, dir, skin._bitmaps);
                skin.JudgmentShine = RespectVSpriteLayer.Parse(
                    root["judgmentShine"] as JObject, dir, skin._bitmaps);

                var sharedUnder = new List<RespectVSpriteLayer>();
                var sharedOver = new List<RespectVSpriteLayer>();

                JArray frameLayers = root["frameLayers"] as JArray;
                if (frameLayers != null)
                {
                    foreach (JToken tok in frameLayers)
                    {
                        RespectVSpriteLayer layer = RespectVSpriteLayer.Parse(
                            tok as JObject, dir, skin._bitmaps);
                        if (layer == null) continue;
                        if (IsOffCenterAnimatedShine(layer)) continue;
                        ExpandBounds(skin, layer);
                        if (layer.Order < 100) sharedUnder.Add(layer);
                        else sharedOver.Add(layer);
                    }
                }

                JObject modesObj = root["modes"] as JObject;
                if (modesObj != null)
                {
                    foreach (JProperty prop in modesObj.Properties())
                    {
                        string modeName = prop.Name;
                        JObject mObj = prop.Value as JObject;
                        if (mObj == null) continue;

                        JObject buttonsObj = mObj["buttons"] as JObject;
                        int colCount = modeName == "4B" ? 4
                            : modeName == "5B" ? 5
                            : modeName == "7B" ? 7
                            : 6;
                        JToken ccTok = mObj["columnCount"];
                        if (ccTok != null && ccTok.Type != JTokenType.Null)
                        {
                            try { colCount = Math.Max(1, Math.Min(12, (int)ccTok)); }
                            catch { }
                        }
                        else if (modeName == "8B" && buttonsObj != null && buttonsObj.Count >= 8)
                        {
                            colCount = 8;
                        }
                        var layout = new RespectVGearModeLayout
                        {
                            ColumnCount = colCount,
                            JudgmentLine = RespectVSpriteLayer.Parse(mObj["judgmentLine"] as JObject, dir, skin._bitmaps)
                        };
                        layout.UnderNoteLayers.AddRange(sharedUnder);
                        layout.OverNoteLayers.AddRange(sharedOver);

                        if (buttonsObj != null)
                        {
                            foreach (JProperty bProp in buttonsObj.Properties())
                            {
                                int btnNum;
                                if (!int.TryParse(bProp.Name, out btnNum) || btnNum < 1) continue;
                                JObject bObj = bProp.Value as JObject;
                                if (bObj == null) continue;

                                var slot = new RespectVGearButtonSlot
                                {
                                    Normal = RespectVSpriteLayer.Parse(bObj["normal"] as JObject, dir, skin._bitmaps),
                                    Hit = RespectVSpriteLayer.Parse(bObj["hit"] as JObject, dir, skin._bitmaps),
                                    KeyPressBar = RespectVSpriteLayer.Parse(bObj["keypressbar"] as JObject, dir, skin._bitmaps)
                                };
                                JArray decos = bObj["decos"] as JArray;
                                if (decos != null)
                                {
                                    foreach (JToken dt in decos)
                                    {
                                        RespectVSpriteLayer dLayer = RespectVSpriteLayer.Parse(
                                            dt as JObject, dir, skin._bitmaps);
                                        if (dLayer != null) slot.Decos.Add(dLayer);
                                    }
                                }
                                layout.Buttons[btnNum] = slot;

                                if (slot.Normal != null)
                                {
                                    layout.OverNoteLayers.Add(slot.Normal);
                                }
                                foreach (RespectVSpriteLayer deco in slot.Decos)
                                {
                                    if (deco.Order < 100) layout.UnderNoteLayers.Add(deco);
                                    else layout.OverNoteLayers.Add(deco);
                                }
                                if (slot.Hit != null && btnNum <= colCount)
                                {
                                    AddHitOverlay(layout, btnNum - 1, slot.Hit);
                                }
                            }
                        }

                        JArray extrasArr = mObj["extras"] as JArray;
                        if (extrasArr != null)
                        {
                            foreach (JToken et in extrasArr)
                            {
                                RespectVSpriteLayer layer = RespectVSpriteLayer.Parse(
                                    et as JObject, dir, skin._bitmaps);
                                if (layer == null) continue;
                                if (IsOffCenterAnimatedShine(layer)) continue;

                                if (IsHitButtonLayer(layer))
                                {
                                    int col = EstimateColumnFromUnityX(layer.X, colCount, skin.LaneWidth);
                                    AddHitOverlay(layout, col, layer);
                                }
                                else
                                {
                                    ExpandBounds(skin, layer);
                                    if (layer.Order < 100) layout.UnderNoteLayers.Add(layer);
                                    else layout.OverNoteLayers.Add(layer);
                                }
                            }
                        }

                        layout.UnderNoteLayers.Sort((a, b) => a.Order.CompareTo(b.Order));
                        layout.OverNoteLayers.Sort((a, b) => a.Order.CompareTo(b.Order));
                        skin._modes[modeName] = layout;
                    }
                }

                // Clamp outer horizontal extent so decorative wings look framed without squeezing lanes tiny.
                float minHalf = skin.LaneWidth * 0.5f + 12f;
                skin.OuterMinX = Math.Max(-420f, Math.Min(-minHalf, skin.OuterMinX));
                skin.OuterMaxX = Math.Min(420f, Math.Max(minHalf, skin.OuterMaxX));
                return skin;
            }
            catch (Exception)
            {
                skin?.Dispose();
                return null;
            }
        }

        private static bool IsOffCenterAnimatedShine(RespectVSpriteLayer layer)
        {
            if (layer == null) return false;
            return layer.Name.IndexOf("JudgmentShine", StringComparison.OrdinalIgnoreCase) >= 0 &&
                (layer.PivotX > 0.85f || layer.PivotX < 0.15f);
        }

        private static bool IsHitButtonLayer(RespectVSpriteLayer layer)
        {
            if (layer == null) return false;
            return layer.Name.IndexOf("Hit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                layer.File.IndexOf("_hit", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int EstimateColumnFromUnityX(float ux, int cols, float laneWidth)
        {
            if (cols <= 1) return 0;
            double lw = laneWidth > 10f ? laneWidth : 480.0;
            double colW = lw / cols;
            int col = (int)Math.Floor((ux + lw * 0.5) / colW);
            return Math.Max(0, Math.Min(cols - 1, col));
        }

        private static void AddHitOverlay(
            RespectVGearModeLayout layout,
            int col,
            RespectVSpriteLayer layer)
        {
            List<RespectVSpriteLayer> list;
            if (!layout.HitColumnOverlays.TryGetValue(col, out list))
            {
                list = new List<RespectVSpriteLayer>(2);
                layout.HitColumnOverlays[col] = list;
            }
            list.Add(layer);
        }

        private static void ExpandBounds(RespectVGearSkin skin, RespectVSpriteLayer layer)
        {
            if (layer == null || layer.BlendMode != RespectVSpriteBlendMode.Normal) return;
            float effSx = layer.ScaleX * (layer.FlipX ? -1f : 1f);
            float effSy = layer.ScaleY * (layer.FlipY ? -1f : 1f);
            float sw = layer.W * Math.Abs(effSx);
            if (sw > 900f) return;

            float lx0 = -layer.PivotX * layer.W * effSx;
            float lx1 = (1f - layer.PivotX) * layer.W * effSx;
            float ly0 = -layer.PivotY * layer.H * effSy;
            float ly1 = (1f - layer.PivotY) * layer.H * effSy;

            float left, right;
            if (Math.Abs(layer.RotZ) > 0.05f)
            {
                double rad = layer.RotZ * (Math.PI / 180.0);
                float cos = (float)Math.Cos(rad);
                float sin = (float)Math.Sin(rad);
                float x00 = layer.X + lx0 * cos - ly0 * sin;
                float x10 = layer.X + lx1 * cos - ly0 * sin;
                float x01 = layer.X + lx0 * cos - ly1 * sin;
                float x11 = layer.X + lx1 * cos - ly1 * sin;
                left = Math.Min(Math.Min(x00, x10), Math.Min(x01, x11));
                right = Math.Max(Math.Max(x00, x10), Math.Max(x01, x11));
            }
            else
            {
                left = layer.X + Math.Min(lx0, lx1);
                right = layer.X + Math.Max(lx0, lx1);
            }

            if (left < skin.OuterMinX && left >= -440f) skin.OuterMinX = left;
            if (right > skin.OuterMaxX && right <= 440f) skin.OuterMaxX = right;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (Bitmap bmp in _bitmaps.Values)
            {
                if (bmp != null) bmp.Dispose();
            }
            _bitmaps.Clear();
        }
    }

    internal sealed class RespectVNoteSpriteEntry
    {
        public Bitmap Bitmap;
        public float W;
        public float H;
        public float BorderLeft;
        public float BorderBottom;
        public float BorderRight;
        public float BorderTop;
    }

    /// <summary>
    /// Loaded DJMAX RESPECT V Note skin (4B/5B/6B track single &amp; 9-slice long notes + shared FX/Side notes).
    /// </summary>
    internal sealed class RespectVNoteSkin : IDisposable
    {
        private readonly Dictionary<string, Bitmap> _bitmaps =
            new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RespectVNoteSpriteEntry[]> _singleByMode =
            new Dictionary<string, RespectVNoteSpriteEntry[]>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RespectVNoteSpriteEntry[]> _longByMode =
            new Dictionary<string, RespectVNoteSpriteEntry[]>(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        private RespectVNoteSkin(string id, string displayName)
        {
            Id = id;
            DisplayName = displayName;
        }

        public string Id { get; }
        public string DisplayName { get; }
        public Bitmap FxLeft { get; private set; }
        public Bitmap FxRight { get; private set; }
        public Bitmap SideLeft { get; private set; }
        public Bitmap SideRight { get; private set; }

        public bool TryGetTrackSprites(
            int visualColumnCount,
            int columnIndex,
            out RespectVNoteSpriteEntry single,
            out RespectVNoteSpriteEntry longNote)
        {
            single = null;
            longNote = null;
            string mode = visualColumnCount <= 4 ? "4B"
                : visualColumnCount == 5 ? "5B"
                : visualColumnCount == 6 ? "6B"
                : visualColumnCount == 7 ? "7B"
                : "8B";
            RespectVNoteSpriteEntry[] singles;
            RespectVNoteSpriteEntry[] longs;
            string resolvedMode = mode;
            int mappedColumnIndex = columnIndex;
            if (!_singleByMode.TryGetValue(mode, out singles) || singles == null || singles.Length == 0)
            {
                if (visualColumnCount == 7 && _singleByMode.TryGetValue("8B", out singles) && singles != null && singles.Length >= 8)
                {
                    resolvedMode = "8B";
                    if (columnIndex == 6) mappedColumnIndex = 7;
                }
                else if (_singleByMode.TryGetValue("6B", out singles) && singles != null && singles.Length > 0)
                {
                    resolvedMode = "6B";
                }
                else if (_singleByMode.TryGetValue("4B", out singles) && singles != null && singles.Length > 0)
                {
                    resolvedMode = "4B";
                }
                else
                {
                    return false;
                }
            }
            _longByMode.TryGetValue(resolvedMode, out longs);
            int idx = Math.Max(0, Math.Min(singles.Length - 1, mappedColumnIndex));
            single = singles[idx];
            if (longs != null && idx < longs.Length)
            {
                longNote = longs[idx];
            }
            return single != null && single.Bitmap != null;
        }

        public static RespectVNoteSkin Load(RespectVSkinDescriptor descriptor)
        {
            if (descriptor == null || !descriptor.HasAssetDirectory) return null;
            string dir = descriptor.DirectoryPath;
            string manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath)) return null;

            RespectVNoteSkin skin = null;
            try
            {
                JObject root = JObject.Parse(File.ReadAllText(manifestPath));
                skin = new RespectVNoteSkin(descriptor.Id, descriptor.DisplayName);

                JObject modes = root["modes"] as JObject;
                if (modes != null)
                {
                    LoadModeTracks(skin, dir, modes["4B"] as JObject, "4B", 4);
                    LoadModeTracks(skin, dir, modes["5B"] as JObject, "5B", 5);
                    LoadModeTracks(skin, dir, modes["6B"] as JObject, "6B", 6);
                    LoadModeTracks(skin, dir, modes["7B"] as JObject, "7B", 7);
                    LoadModeTracks(skin, dir, modes["8B"] as JObject, "8B", 8);
                }

                // Shared L/R FX and side note sprites live in <SkinRoot>\Notes\_common\
                // (falling back to sibling LocalAssets\RespectV\Notes\_common\ for EZ2ON packs).
                string notesParent = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(notesParent))
                {
                    string fallbackNotesParent = null;
                    string skinRoot = Path.GetDirectoryName(notesParent);
                    string localAssets = !string.IsNullOrEmpty(skinRoot) ? Path.GetDirectoryName(skinRoot) : null;
                    if (!string.IsNullOrEmpty(localAssets))
                    {
                        fallbackNotesParent = Path.Combine(localAssets, "RespectV", "Notes");
                    }
                    skin.FxLeft = LoadShared(skin, notesParent, "_common", "note_L1_r.png")
                        ?? (fallbackNotesParent != null ? LoadShared(skin, fallbackNotesParent, "_common", "note_L1_r.png") : null);
                    skin.FxRight = LoadShared(skin, notesParent, "_common", "note_R1_r.png")
                        ?? (fallbackNotesParent != null ? LoadShared(skin, fallbackNotesParent, "_common", "note_R1_r.png") : null);
                    skin.SideLeft = LoadShared(skin, notesParent, "_common", "note_L1_b.png")
                        ?? (fallbackNotesParent != null ? LoadShared(skin, fallbackNotesParent, "_common", "note_L1_b.png") : null);
                    skin.SideRight = LoadShared(skin, notesParent, "_common", "note_R1_y.png")
                        ?? (fallbackNotesParent != null ? LoadShared(skin, fallbackNotesParent, "_common", "note_R1_y.png") : null);
                }

                return skin;
            }
            catch (Exception)
            {
                skin?.Dispose();
                return null;
            }
        }

        private static void LoadModeTracks(
            RespectVNoteSkin skin,
            string dir,
            JObject modeObj,
            string modeName,
            int count)
        {
            if (modeObj == null) return;
            var singles = new RespectVNoteSpriteEntry[count];
            var longs = new RespectVNoteSpriteEntry[count];
            bool any = false;
            for (int i = 0; i < count; i++)
            {
                JObject trackObj = modeObj["Track" + (i + 1)] as JObject;
                if (trackObj == null) continue;
                singles[i] = ParseNoteEntry(skin, dir, trackObj["single"] as JObject);
                longs[i] = ParseNoteEntry(skin, dir, trackObj["long"] as JObject);
                if (singles[i] != null) any = true;
            }
            if (any)
            {
                skin._singleByMode[modeName] = singles;
                skin._longByMode[modeName] = longs;
            }
        }

        private static RespectVNoteSpriteEntry ParseNoteEntry(
            RespectVNoteSkin skin,
            string dir,
            JObject obj)
        {
            if (obj == null) return null;
            string file = (string)obj["file"];
            if (string.IsNullOrWhiteSpace(file)) return null;

            string fullPath;
            if (!Files.SafeChartPath.TryResolveContainedPath(dir, file, out fullPath))
            {
                return null;
            }
            Bitmap bmp = LoadCached(skin, fullPath);
            if (bmp == null) return null;

            float bl = 0f, bb = 0f, br = 0f, bt = 0f;
            JArray border = obj["border"] as JArray;
            if (border != null && border.Count >= 4)
            {
                bl = (float)border[0];
                bb = (float)border[1];
                br = (float)border[2];
                bt = (float)border[3];
            }

            float w = obj["w"] != null ? (float)obj["w"] : bmp.Width;
            float h = obj["h"] != null ? (float)obj["h"] : bmp.Height;

            return new RespectVNoteSpriteEntry
            {
                Bitmap = bmp,
                W = w > 0.1f ? w : bmp.Width,
                H = h > 0.1f ? h : bmp.Height,
                BorderLeft = bl,
                BorderBottom = bb,
                BorderRight = br,
                BorderTop = bt
            };
        }

        private static Bitmap LoadShared(
            RespectVNoteSkin skin,
            string notesParent,
            string sub,
            string fileName)
        {
            return LoadCached(skin, Path.Combine(notesParent, sub, fileName));
        }

        private static Bitmap LoadCached(RespectVNoteSkin skin, string fullPath)
        {
            Bitmap bmp;
            if (skin._bitmaps.TryGetValue(fullPath, out bmp))
            {
                return bmp;
            }
            bmp = TechnikaStageTheme.LoadBitmapUnpinned(fullPath);
            skin._bitmaps[fullPath] = bmp;
            return bmp;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (Bitmap bmp in _bitmaps.Values)
            {
                if (bmp != null) bmp.Dispose();
            }
            _bitmaps.Clear();
        }
    }

    /// <summary>
    /// Loaded DJMAX RESPECT V Coolbomb hit-burst sprite animation (60fps frame sequence).
    /// </summary>
    internal sealed class RespectVCoolbombSkin : IDisposable
    {
        private bool _disposed;

        private RespectVCoolbombSkin(string id, string displayName, double fps, Bitmap[] normal, Bitmap[] max)
        {
            Id = id;
            DisplayName = displayName;
            Fps = fps > 1.0 ? fps : 60.0;
            NormalFrames = normal;
            MaxFrames = max;
        }

        public string Id { get; }
        public string DisplayName { get; }
        public double Fps { get; }
        public Bitmap[] NormalFrames { get; }
        public Bitmap[] MaxFrames { get; }

        public Bitmap[] PreferredFrames =>
            (MaxFrames != null && MaxFrames.Length > 0) ? MaxFrames : NormalFrames;

        public double DurationMs
        {
            get
            {
                Bitmap[] frames = PreferredFrames;
                if (frames == null || frames.Length == 0) return 260.0;
                return Math.Max(140.0, (frames.Length / Fps) * 1000.0);
            }
        }

        public static RespectVCoolbombSkin Load(RespectVSkinDescriptor descriptor)
        {
            if (descriptor == null || !descriptor.HasAssetDirectory) return null;
            string dir = descriptor.DirectoryPath;
            string manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath)) return null;

            Bitmap[] maxFrames = null;
            Bitmap[] normalFrames = null;
            try
            {
                JObject root = JObject.Parse(File.ReadAllText(manifestPath));
                double fps = root["fps"] != null ? (double)root["fps"] : 60.0;
                maxFrames = LoadFrameList(dir, root["maxFrames"] as JArray);
                normalFrames = maxFrames.Length > 0
                    ? new Bitmap[0] // Avoid loading duplicate sequence if maxFrames is present
                    : LoadFrameList(dir, root["normalFrames"] as JArray);
                if (maxFrames.Length == 0 && normalFrames.Length == 0) return null;
                return new RespectVCoolbombSkin(descriptor.Id, descriptor.DisplayName, fps, normalFrames, maxFrames);
            }
            catch (Exception)
            {
                DisposeArray(maxFrames);
                DisposeArray(normalFrames);
                return null;
            }
        }

        private static Bitmap[] LoadFrameList(string dir, JArray arr)
        {
            if (arr == null || arr.Count == 0) return new Bitmap[0];
            var list = new List<Bitmap>(arr.Count);
            try
            {
                foreach (JToken tok in arr)
                {
                    string rel = (string)tok;
                    if (string.IsNullOrWhiteSpace(rel)) continue;
                    string fullPath;
                    if (!Files.SafeChartPath.TryResolveContainedPath(dir, rel, out fullPath)) continue;
                    Bitmap bmp = TechnikaStageTheme.LoadBitmapUnpinned(fullPath);
                    if (bmp != null) list.Add(bmp);
                }
                return list.ToArray();
            }
            catch
            {
                for (int i = 0; i < list.Count; i++)
                {
                    list[i]?.Dispose();
                }
                throw;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DisposeArray(NormalFrames);
            DisposeArray(MaxFrames);
        }

        private static void DisposeArray(Bitmap[] arr)
        {
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] != null) arr[i].Dispose();
            }
        }
    }

    /// <summary>
    /// Loaded DJMAX RESPECT V Judgement sprite set (MAX / 100..1 / BREAK).
    /// </summary>
    internal sealed class RespectVJudgementSkin : IDisposable
    {
        private bool _disposed;

        private RespectVJudgementSkin(string id, string displayName)
        {
            Id = id;
            DisplayName = displayName;
        }

        public string Id { get; }
        public string DisplayName { get; }
        public Bitmap MaxSprite { get; private set; }
        public Bitmap Score100Sprite { get; private set; }

        public Bitmap ActiveHitSprite => MaxSprite ?? Score100Sprite;

        public static RespectVJudgementSkin Load(RespectVSkinDescriptor descriptor)
        {
            if (descriptor == null || !descriptor.HasAssetDirectory) return null;
            string dir = descriptor.DirectoryPath;
            string manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath)) return null;

            RespectVJudgementSkin skin = null;
            try
            {
                JObject root = JObject.Parse(File.ReadAllText(manifestPath));
                JObject sprites = root["sprites"] as JObject;
                if (sprites == null) return null;

                skin = new RespectVJudgementSkin(descriptor.Id, descriptor.DisplayName);
                string maxRel = (string)sprites["MAX"];
                string s100Rel = (string)sprites["100"];
                string resolvedPath;
                if (!string.IsNullOrWhiteSpace(maxRel) &&
                    Files.SafeChartPath.TryResolveContainedPath(dir, maxRel, out resolvedPath))
                {
                    skin.MaxSprite = TechnikaStageTheme.LoadBitmapUnpinned(resolvedPath);
                }
                if (!string.IsNullOrWhiteSpace(s100Rel) &&
                    Files.SafeChartPath.TryResolveContainedPath(dir, s100Rel, out resolvedPath))
                {
                    skin.Score100Sprite = TechnikaStageTheme.LoadBitmapUnpinned(resolvedPath);
                }
                if (skin.ActiveHitSprite == null)
                {
                    skin.Dispose();
                    return null;
                }
                return skin;
            }
            catch (Exception)
            {
                skin?.Dispose();
                return null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (MaxSprite != null) { MaxSprite.Dispose(); MaxSprite = null; }
            if (Score100Sprite != null) { Score100Sprite.Dispose(); Score100Sprite = null; }
        }
    }

    /// <summary>
    /// Loaded DJMAX RESPECT V Combo bitmap font set (COMBO label + digits 0..9).
    /// </summary>
    internal sealed class RespectVComboSkin : IDisposable
    {
        private bool _disposed;

        private RespectVComboSkin(string id, string displayName)
        {
            Id = id;
            DisplayName = displayName;
        }

        public string Id { get; }
        public string DisplayName { get; }
        public Bitmap Label { get; private set; }
        public Bitmap[] Digits { get; } = new Bitmap[10];

        public bool HasAllDigits
        {
            get
            {
                for (int i = 0; i < 10; i++)
                {
                    if (Digits[i] == null) return false;
                }
                return true;
            }
        }

        public static RespectVComboSkin Load(RespectVSkinDescriptor descriptor)
        {
            if (descriptor == null || !descriptor.HasAssetDirectory) return null;
            string dir = descriptor.DirectoryPath;
            string manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath)) return null;

            RespectVComboSkin skin = null;
            try
            {
                JObject root = JObject.Parse(File.ReadAllText(manifestPath));
                skin = new RespectVComboSkin(descriptor.Id, descriptor.DisplayName);
                string labelRel = (string)root["label"];
                string resolvedPath;
                if (!string.IsNullOrWhiteSpace(labelRel) &&
                    Files.SafeChartPath.TryResolveContainedPath(dir, labelRel, out resolvedPath))
                {
                    skin.Label = TechnikaStageTheme.LoadBitmapUnpinned(resolvedPath);
                }
                JObject digits = root["digits"] as JObject;
                if (digits != null)
                {
                    for (int d = 0; d < 10; d++)
                    {
                        string rel = (string)digits[d.ToString()];
                        if (!string.IsNullOrWhiteSpace(rel) &&
                            Files.SafeChartPath.TryResolveContainedPath(dir, rel, out resolvedPath))
                        {
                            skin.Digits[d] = TechnikaStageTheme.LoadBitmapUnpinned(resolvedPath);
                        }
                    }
                }
                if (!skin.HasAllDigits)
                {
                    skin.Dispose();
                    return null;
                }
                return skin;
            }
            catch (Exception)
            {
                skin?.Dispose();
                return null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (Label != null) { Label.Dispose(); Label = null; }
            for (int i = 0; i < Digits.Length; i++)
            {
                if (Digits[i] != null) { Digits[i].Dispose(); Digits[i] = null; }
            }
        }
    }

    /// <summary>
    /// Active bundle of the 5 customizable DJMAX RESPECT V skin slots for VSRG gameplay preview.
    /// Any slot may be null (falling back cleanly to built-in vector rendering).
    /// </summary>
    internal sealed class RespectVSkinBundle : IDisposable
    {
        private bool _disposed;

        public RespectVGearSkin Gear { get; private set; }
        public RespectVNoteSkin Note { get; private set; }
        public RespectVCoolbombSkin Coolbomb { get; private set; }
        public RespectVJudgementSkin Judgement { get; private set; }
        public RespectVComboSkin Combo { get; private set; }

        public string GearId { get; private set; } = RespectVSkinDescriptor.VectorId;
        public string NoteId { get; private set; } = RespectVSkinDescriptor.VectorId;
        public string CoolbombId { get; private set; } = RespectVSkinDescriptor.VectorId;
        public string JudgementId { get; private set; } = RespectVSkinDescriptor.VectorId;
        public string ComboId { get; private set; } = RespectVSkinDescriptor.VectorId;

        public bool SetGear(RespectVSkinDescriptor descriptor)
        {
            string id = descriptor == null ? RespectVSkinDescriptor.VectorId : descriptor.Id;
            if (string.Equals(GearId, id, StringComparison.OrdinalIgnoreCase)) return false;
            RespectVGearSkin next = RespectVGearSkin.Load(descriptor);
            RespectVGearSkin prev = Gear;
            Gear = next;
            GearId = next != null ? next.Id : RespectVSkinDescriptor.VectorId;
            if (prev != null) prev.Dispose();
            return true;
        }

        public bool SetNote(RespectVSkinDescriptor descriptor)
        {
            string id = descriptor == null ? RespectVSkinDescriptor.VectorId : descriptor.Id;
            if (string.Equals(NoteId, id, StringComparison.OrdinalIgnoreCase)) return false;
            RespectVNoteSkin next = RespectVNoteSkin.Load(descriptor);
            RespectVNoteSkin prev = Note;
            Note = next;
            NoteId = next != null ? next.Id : RespectVSkinDescriptor.VectorId;
            if (prev != null) prev.Dispose();
            return true;
        }

        public bool SetCoolbomb(RespectVSkinDescriptor descriptor)
        {
            string id = descriptor == null ? RespectVSkinDescriptor.VectorId : descriptor.Id;
            if (string.Equals(CoolbombId, id, StringComparison.OrdinalIgnoreCase)) return false;
            RespectVCoolbombSkin next = RespectVCoolbombSkin.Load(descriptor);
            RespectVCoolbombSkin prev = Coolbomb;
            Coolbomb = next;
            CoolbombId = next != null ? next.Id : RespectVSkinDescriptor.VectorId;
            if (prev != null) prev.Dispose();
            return true;
        }

        public bool SetJudgement(RespectVSkinDescriptor descriptor)
        {
            string id = descriptor == null ? RespectVSkinDescriptor.VectorId : descriptor.Id;
            if (string.Equals(JudgementId, id, StringComparison.OrdinalIgnoreCase)) return false;
            RespectVJudgementSkin next = RespectVJudgementSkin.Load(descriptor);
            RespectVJudgementSkin prev = Judgement;
            Judgement = next;
            JudgementId = next != null ? next.Id : RespectVSkinDescriptor.VectorId;
            if (prev != null) prev.Dispose();
            return true;
        }

        public bool SetCombo(RespectVSkinDescriptor descriptor)
        {
            string id = descriptor == null ? RespectVSkinDescriptor.VectorId : descriptor.Id;
            if (string.Equals(ComboId, id, StringComparison.OrdinalIgnoreCase)) return false;
            RespectVComboSkin next = RespectVComboSkin.Load(descriptor);
            RespectVComboSkin prev = Combo;
            Combo = next;
            ComboId = next != null ? next.Id : RespectVSkinDescriptor.VectorId;
            if (prev != null) prev.Dispose();
            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (Gear != null) { Gear.Dispose(); Gear = null; }
            if (Note != null) { Note.Dispose(); Note = null; }
            if (Coolbomb != null) { Coolbomb.Dispose(); Coolbomb = null; }
            if (Judgement != null) { Judgement.Dispose(); Judgement = null; }
            if (Combo != null) { Combo.Dispose(); Combo = null; }
        }
    }
}
