using System;
using System.Collections.Generic;
using System.Drawing;
using DJMaxEditor.DJMax;
using DJMaxEditor.Modes;
using DJMaxEditor.Preview;

namespace DJMaxEditor.Controls.Editor.Renderers.Events
{
    /// <summary>
    /// Shared bounded LRU cache for unpacked DJMAX RESPECT V / Trilogy note skins used by the chart
    /// editor (Vertical, Horizontal Timeline, and Notes palette). Keeps active skins alive across
    /// open tabs to prevent use-after-dispose crashes, memoizes failed loads to avoid per-note disk
    /// reparsing, and clears <see cref="GraphicsWrapper"/> on eviction.
    /// </summary>
    internal static class RespectVEditorNoteSkinCache
    {
        private const int MaxCachedSkins = 8;

        private static readonly object Sync = new object();
        private static readonly Dictionary<string, RespectVNoteSkin> LoadedSkins =
            new Dictionary<string, RespectVNoteSkin>(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<string> LruOrder = new LinkedList<string>();
        private static readonly HashSet<string> FailedIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<RespectVNoteSkin> LiveSkinSet = new HashSet<RespectVNoteSkin>();
        private static readonly Dictionary<Bitmap, Bitmap> RotatedCache = new Dictionary<Bitmap, Bitmap>();

        public static bool IsAlive(RespectVNoteSkin skin)
        {
            if (skin == null) return false;
            lock (Sync)
            {
                return LiveSkinSet.Contains(skin);
            }
        }

        public static RespectVNoteSkin GetOrLoad(RespectVSkinDescriptor descriptor)
        {
            if (descriptor == null || !descriptor.HasAssetDirectory || string.IsNullOrWhiteSpace(descriptor.Id))
            {
                return null;
            }
            lock (Sync)
            {
                RespectVNoteSkin existing;
                if (LoadedSkins.TryGetValue(descriptor.Id, out existing))
                {
                    TouchLruUnlocked(descriptor.Id);
                    return existing;
                }
                if (FailedIds.Contains(descriptor.Id))
                {
                    return null;
                }

                RespectVNoteSkin next = RespectVNoteSkin.Load(descriptor);
                if (next == null)
                {
                    FailedIds.Add(descriptor.Id);
                    return null;
                }

                while (LoadedSkins.Count >= MaxCachedSkins && LruOrder.Last != null)
                {
                    string oldestId = LruOrder.Last.Value;
                    LruOrder.RemoveLast();
                    RespectVNoteSkin evicted;
                    if (LoadedSkins.TryGetValue(oldestId, out evicted))
                    {
                        LoadedSkins.Remove(oldestId);
                        LiveSkinSet.Remove(evicted);
                        ClearRotatedCacheUnlocked();
                        GraphicsWrapper.ClearCache();
                        evicted.Dispose();
                    }
                }

                LoadedSkins[descriptor.Id] = next;
                LiveSkinSet.Add(next);
                LruOrder.AddFirst(descriptor.Id);
                return next;
            }
        }

        private static void TouchLruUnlocked(string id)
        {
            for (LinkedListNode<string> node = LruOrder.First; node != null; node = node.Next)
            {
                if (string.Equals(node.Value, id, StringComparison.OrdinalIgnoreCase))
                {
                    if (node != LruOrder.First)
                    {
                        LruOrder.Remove(node);
                        LruOrder.AddFirst(node);
                    }
                    return;
                }
            }
            LruOrder.AddFirst(id);
        }

        /// <summary>
        /// Returns a 90-degree clockwise rotated copy of a vertical Respect V note sprite
        /// so its hit edge (bottom) faces left along the horizontal timeline and its tail
        /// direction (top) extends right along the time axis.
        /// </summary>
        public static Bitmap GetRotated90CwBitmap(Bitmap verticalSource)
        {
            if (verticalSource == null) return null;
            lock (Sync)
            {
                Bitmap cached;
                if (RotatedCache.TryGetValue(verticalSource, out cached))
                {
                    return cached;
                }
                var rotated = (Bitmap)verticalSource.Clone();
                rotated.RotateFlip(RotateFlipType.Rotate90FlipNone);
                RotatedCache[verticalSource] = rotated;
                return rotated;
            }
        }

        public static void Clear()
        {
            lock (Sync)
            {
                ClearRotatedCacheUnlocked();
                GraphicsWrapper.ClearCache();
                foreach (RespectVNoteSkin skin in LoadedSkins.Values)
                {
                    if (skin != null) skin.Dispose();
                }
                LoadedSkins.Clear();
                LruOrder.Clear();
                LiveSkinSet.Clear();
                FailedIds.Clear();
            }
        }

        private static void ClearRotatedCacheUnlocked()
        {
            foreach (Bitmap bmp in RotatedCache.Values)
            {
                if (bmp != null) bmp.Dispose();
            }
            RotatedCache.Clear();
        }
    }

    /// <summary>
    /// Editor Note Skin renderer backed by an unpacked DJMAX RESPECT V Note skin folder
    /// (<c>LocalAssets\RespectV\Notes\&lt;id&gt;</c>). Renders official note sprites on both
    /// the Vertical VSRG editor (via <see cref="GetLoadedSkin"/>) and Horizontal Timeline
    /// canvases as well as the left-side Notes template palette.
    /// </summary>
    internal sealed class RespectVNoteEventRenderer : EventRenderer
    {
        private readonly RespectVSkinDescriptor _descriptor;
        private readonly string _displayName;

        public RespectVNoteEventRenderer(RespectVSkinDescriptor descriptor)
        {
            _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
            _displayName = FormatThemeName(descriptor);
        }

        public RespectVSkinDescriptor Descriptor => _descriptor;

        public string SkinId => _descriptor.Id;

        internal HorizontalTrackRoleMap RoleMap { get; set; }

        public override string GetName()
        {
            return _displayName;
        }

        internal RespectVNoteSkin GetLoadedSkin()
        {
            return RespectVEditorNoteSkinCache.GetOrLoad(_descriptor);
        }

        public override IEnumerable<KeyValuePair<string, EventData>> GetTemplates()
        {
            var list = new List<KeyValuePair<string, EventData>>
            {
                CreateNoteFromEventData("Basic note", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.BasicNote,
                    TrackId = 3
                }),
                CreateNoteFromEventData("Long note", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.BasicNote,
                    Duration = 12,
                    TrackId = 4
                }),
                CreateNoteFromEventData("Tempo", new EventData { EventType = EventType.Tempo }),
                CreateNoteFromEventData("Volume", new EventData { EventType = EventType.Volume }),
                CreateNoteFromEventData("Beat", new EventData { EventType = EventType.Beat }),
                CreateNoteFromEventData("Video start", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.VideoStart
                })
            };
            return list;
        }

        public override void DrawZones(
            GraphicsWrapper g,
            int trackIndex,
            int trackX,
            int trackY,
            int width,
            int height,
            Rectangle bounds)
        {
        }

        public override void RenderEventData(
            GraphicsWrapper g,
            EventData eventData,
            Rectangle eventRectangle,
            int centerX,
            int centerY)
        {
            switch (eventData.EventType)
            {
                case EventType.Note:
                    RenderNote(g, eventData, eventRectangle, centerX, centerY);
                    break;
                case EventType.Tempo:
                    DrawImage(g, DJMRessources.metronome, centerX - 45, centerY - 45, 90, 90);
                    break;
                case EventType.Volume:
                    DrawImage(g, DJMRessources.volume, centerX - 32, centerY - 32, 64, 64);
                    break;
                case EventType.Beat:
                    DrawImage(g, DJMRessources.beat, centerX - 45, centerY - 45, 90, 90);
                    break;
                default:
                    DrawImage(g, DJMRessources.unknowNote, eventRectangle.X, eventRectangle.Y, 90, 90);
                    break;
            }
        }

        public override void RenderNote(
            GraphicsWrapper g,
            EventData eventData,
            Rectangle eventRectangle,
            int centerX,
            int centerY)
        {
            if (eventData.Attribute == (byte)EventAttribute.VideoStart)
            {
                DrawImage(g, DJMRessources.videoStart, centerX - 45, centerY - 45, 90, 90);
                return;
            }

            RespectVNoteSkin skin = GetLoadedSkin();
            if (skin == null ||
                !TryRenderSkinnedNote(
                    g,
                    skin,
                    eventData,
                    eventRectangle,
                    centerX,
                    centerY,
                    RoleMap,
                    _descriptor.IsTrilogy))
            {
                DrawImage(g, DJMRessources.Note_Basic, centerX - 45, centerY - 45, 90, 90);
            }
        }

        internal static bool TryRenderSkinnedNote(
            GraphicsWrapper g,
            RespectVNoteSkin skin,
            EventData eventData,
            Rectangle eventRectangle,
            int centerX,
            int centerY,
            HorizontalTrackRoleMap roleMap,
            bool isTrilogySkin)
        {
            if (skin == null || eventData == null)
            {
                return false;
            }

            RespectVNoteSpriteEntry headEntry;
            RespectVNoteSpriteEntry longEntry;
            Bitmap headSrc;
            Bitmap longSrc;
            bool isSpecialTrack;
            ResolveTrackSprites(
                skin,
                eventData.TrackId,
                roleMap,
                isTrilogySkin,
                out headEntry,
                out longEntry,
                out headSrc,
                out longSrc,
                out isSpecialTrack);
            if (headSrc == null)
            {
                return false;
            }

            bool isLong = eventData.Duration > 6 && eventData.VirtualDuration > 0;
            bool isPalettePreview =
                eventRectangle.X == 0 &&
                eventRectangle.Y == 0 &&
                eventRectangle.Width == 90 &&
                eventRectangle.Height == 90 &&
                centerX == 70 &&
                centerY == 70;

            if (isPalettePreview)
            {
                RenderPalettePreview(g, headSrc, longSrc ?? headSrc, longEntry, isLong, centerX, centerY);
                return true;
            }

            RenderHorizontalTimelineNote(
                g,
                headSrc,
                longSrc ?? headSrc,
                longEntry,
                isSpecialTrack,
                isLong,
                eventData.VirtualDuration,
                centerX,
                centerY);
            return true;
        }

        private static void RenderPalettePreview(
            GraphicsWrapper g,
            Bitmap headSrc,
            Bitmap longSrc,
            RespectVNoteSpriteEntry longEntry,
            bool isLong,
            int centerX,
            int centerY)
        {
            // Virtual preview box in NoteSelectForm is 140x140 centered at (70, 70).
            float srcAspect = headSrc.Height / (float)Math.Max(1, headSrc.Width);
            int previewW = 104;
            int headH;
            if (srcAspect > 0.95f)
            {
                // Tall character-style notes (e.g. NoteCat): fit inside 96x96 preserving aspect ratio.
                headH = 88;
                previewW = Math.Max(48, Math.Min(104, (int)Math.Round(headH / srcAspect)));
            }
            else
            {
                headH = Math.Max(28, Math.Min(56, (int)Math.Round(previewW * srcAspect)));
            }

            if (isLong)
            {
                int bodyW = Math.Max(44, Math.Min(98, previewW));
                int topY = 16;
                int bottomY = 124;
                int totalH = bottomY - topY;
                float bt = longEntry != null ? longEntry.BorderTop : 0f;
                float bb = longEntry != null ? longEntry.BorderBottom : 0f;

                DrawVerticalNineSlice(
                    g,
                    longSrc,
                    centerX - (bodyW / 2),
                    topY,
                    bodyW,
                    totalH,
                    bt,
                    bb);

                // Only overlay a separate head when the skin ships distinct single vs long bitmaps
                // (e.g. Arcaea / Ongeki); unified 9-slice skins already include their head in BorderBottom.
                if (!ReferenceEquals(longSrc, headSrc))
                {
                    int anchorH = Math.Min(headH, 42);
                    int anchorW = Math.Max(bodyW, previewW);
                    DrawFullSprite(
                        g,
                        headSrc,
                        centerX - (anchorW / 2),
                        bottomY - anchorH,
                        anchorW,
                        anchorH);
                }
            }
            else
            {
                DrawFullSprite(
                    g,
                    headSrc,
                    centerX - (previewW / 2),
                    centerY - (headH / 2),
                    previewW,
                    headH);
            }
        }

        private static void RenderHorizontalTimelineNote(
            GraphicsWrapper g,
            Bitmap headSrc,
            Bitmap longSrc,
            RespectVNoteSpriteEntry longEntry,
            bool isSpecialTrack,
            bool isLong,
            int virtualDuration,
            int centerX,
            int centerY)
        {
            // Rotate 90 deg CW so the vertical Respect V playfield aligns cleanly with the
            // left-to-right horizontal timeline: hit edge sits right on the vertical beat line
            // (centerX), and long notes extend seamlessly rightward to centerX + virtualDuration.
            Bitmap rotHead = RespectVEditorNoteSkinCache.GetRotated90CwBitmap(headSrc);
            if (rotHead == null)
            {
                return;
            }

            int noteH = isSpecialTrack ? 92 : 86;
            float rotAspect = rotHead.Width / (float)Math.Max(1, rotHead.Height);
            int noteW = Math.Max(26, Math.Min(64, (int)Math.Round(noteH * rotAspect)));

            if (isLong && virtualDuration > 0)
            {
                Bitmap rotLong = RespectVEditorNoteSkinCache.GetRotated90CwBitmap(longSrc) ?? rotHead;
                int bodyH = isSpecialTrack ? 74 : 78;
                int bodyY = centerY - (bodyH / 2);

                // For wide beveled FX/Side sprites (244x30 -> rotated 30x244), inset srcY past
                // the 45-degree corner bevels so the horizontal ribbon has full-height clean edges.
                int srcY = 0;
                int srcH = rotLong.Height;
                if (isSpecialTrack && rotLong.Height > 80)
                {
                    int bevelInset = Math.Min(28, rotLong.Height / 6);
                    srcY = bevelInset;
                    srcH = Math.Max(16, rotLong.Height - bevelInset * 2);
                }

                // After 90 deg CW rotation: original bottom border is on the left, original top
                // border is on the right.
                int rotW = rotLong.Width;
                int rightCapSrcW = longEntry != null && longEntry.BorderTop >= 1f
                    ? Math.Max(2, Math.Min((int)Math.Round(longEntry.BorderTop), (int)Math.Floor(rotW * 0.35)))
                    : Math.Max(2, Math.Min(6, rotW / 4));
                int leftBorderSrcW = longEntry != null && longEntry.BorderBottom >= 1f
                    ? Math.Max(2, Math.Min((int)Math.Round(longEntry.BorderBottom), (int)Math.Floor(rotW * 0.35)))
                    : Math.Max(2, Math.Min(6, rotW / 4));

                int midStart = Math.Min(leftBorderSrcW, Math.Max(0, rotW - 2));
                int midSpan = Math.Max(1, rotW - midStart - rightCapSrcW);
                // Keep middle sample <= 4px wide so GraphicsWrapper hits its 1D cached strip
                // fast path (zero per-duration cache misses and seamless TileFlipXY edges).
                int sampleW = Math.Min(2, midSpan);
                int sampleX = Math.Max(0, Math.Min(rotW - sampleW, midStart + (midSpan - sampleW) / 2));

                int tailCapDestW = Math.Max(8, Math.Min(18, (int)Math.Round(noteW * 0.48)));
                int bodyStartX = centerX;
                int bodyEndX = centerX + virtualDuration;
                int totalSpan = Math.Max(1, bodyEndX - bodyStartX);
                int clampedCapW = Math.Min(tailCapDestW, totalSpan);
                int stretchW = Math.Max(0, totalSpan - clampedCapW);

                // 1. Continuous stretched long-note body with a tiny overlap tucked under the
                //    right cap so non-integer zoom rounding never reveals a 1px hairline seam.
                if (stretchW > 0)
                {
                    int bodyDrawW = Math.Min(totalSpan, stretchW + 3);
                    g.DrawImage(
                        rotLong,
                        new Rectangle(bodyStartX, bodyY, bodyDrawW, bodyH),
                        sampleX,
                        srcY,
                        sampleW,
                        srcH,
                        GraphicsUnit.Pixel,
                        null);
                }

                // 2. Crisp right tail cap flush with the exact release tick (centerX + virtualDuration).
                int capSrcX = Math.Max(0, rotW - rightCapSrcW);
                g.DrawImage(
                    rotLong,
                    new Rectangle(bodyEndX - clampedCapW, bodyY, clampedCapW, bodyH),
                    capSrcX,
                    srcY,
                    Math.Max(1, rotW - capSrcX),
                    srcH,
                    GraphicsUnit.Pixel,
                    null);
            }

            // 3. Full uncropped note head centered cleanly on the exact beat tick (centerX).
            DrawFullSprite(
                g,
                rotHead,
                centerX - (noteW / 2),
                centerY - (noteH / 2),
                noteW,
                noteH);
        }

        private static void DrawFullSprite(GraphicsWrapper g, Image image, int x, int y, int width, int height)
        {
            if (image == null || width <= 0 || height <= 0)
            {
                return;
            }
            g.DrawImage(
                image,
                new Rectangle(x, y, width, height),
                0f,
                0f,
                image.Width,
                image.Height,
                GraphicsUnit.Pixel,
                null);
        }

        private static void DrawVerticalNineSlice(
            GraphicsWrapper g,
            Bitmap bmp,
            int x,
            int y,
            int width,
            int height,
            float borderTopPx,
            float borderBottomPx)
        {
            if (bmp == null || width <= 0 || height <= 0)
            {
                return;
            }
            int srcW = bmp.Width;
            int srcH = bmp.Height;
            int bt = Math.Max(0, Math.Min((int)Math.Floor(srcH * 0.38), (int)Math.Round(borderTopPx)));
            int bb = Math.Max(0, Math.Min((int)Math.Floor(srcH * 0.38), (int)Math.Round(borderBottomPx)));
            if (bt < 1 && bb < 1)
            {
                bt = Math.Max(1, (int)Math.Round(srcH * 0.2));
                bb = Math.Max(1, (int)Math.Round(srcH * 0.2));
            }
            int srcMidH = Math.Max(1, srcH - bt - bb);

            float scale = width / (float)Math.Max(1, srcW);
            int dstTop = Math.Min(height / 3, Math.Max(1, (int)Math.Round(bt * scale)));
            int dstBot = Math.Min(height / 3, Math.Max(1, (int)Math.Round(bb * scale)));
            int dstMid = Math.Max(0, height - dstTop - dstBot);

            if (dstTop > 0 && bt > 0)
            {
                g.DrawImage(bmp, new Rectangle(x, y, width, dstTop), 0, 0, srcW, bt, GraphicsUnit.Pixel, null);
            }
            if (dstMid > 0)
            {
                g.DrawImage(bmp, new Rectangle(x, y + dstTop, width, dstMid), 0, bt, srcW, srcMidH, GraphicsUnit.Pixel, null);
            }
            if (dstBot > 0 && bb > 0)
            {
                g.DrawImage(bmp, new Rectangle(x, y + dstTop + dstMid, width, dstBot), 0, srcH - bb, srcW, bb, GraphicsUnit.Pixel, null);
            }
        }

        private static void ResolveTrackSprites(
            RespectVNoteSkin skin,
            uint trackId,
            HorizontalTrackRoleMap roleMap,
            bool isTrilogySkin,
            out RespectVNoteSpriteEntry headEntry,
            out RespectVNoteSpriteEntry longEntry,
            out Bitmap head,
            out Bitmap longNote,
            out bool isSpecialTrack)
        {
            headEntry = null;
            longEntry = null;
            head = null;
            longNote = null;
            isSpecialTrack = false;

            VsrgModeProfile vsrgProfile = roleMap != null ? roleMap.VsrgProfile : null;
            VsrgLaneSpec lane;
            if (vsrgProfile != null && vsrgProfile.TryGetLaneByTrack(trackId, out lane))
            {
                if (lane.Role == VsrgLaneRole.FxTrigger)
                {
                    Bitmap fx = lane.ColumnStart == 0 ? skin.FxLeft : skin.FxRight;
                    if (fx != null)
                    {
                        head = fx;
                        longNote = fx;
                        isSpecialTrack = true;
                        return;
                    }
                }
                else if (lane.Role == VsrgLaneRole.SideTrack)
                {
                    Bitmap side = lane.ColumnStart == 0 ? skin.SideLeft : skin.SideRight;
                    if (side != null)
                    {
                        head = side;
                        longNote = side;
                        isSpecialTrack = true;
                        return;
                    }
                }
                else if (skin.TryGetTrackSprites(vsrgProfile.VisualColumnCount, lane.ColumnStart, out headEntry, out longEntry))
                {
                    head = headEntry != null ? headEntry.Bitmap : null;
                    longNote = longEntry != null ? longEntry.Bitmap : head;
                    return;
                }
            }

            if (isTrilogySkin)
            {
                if (trackId == 10 || trackId == 11)
                {
                    int col8 = trackId == 10 ? 0 : 7;
                    if (skin.TryGetTrackSprites(8, col8, out headEntry, out longEntry))
                    {
                        head = headEntry != null ? headEntry.Bitmap : null;
                        longNote = longEntry != null ? longEntry.Bitmap : head;
                        return;
                    }
                }
            }
            else
            {
                if (trackId == 10 && skin.FxLeft != null)
                {
                    head = skin.FxLeft;
                    longNote = skin.FxLeft;
                    isSpecialTrack = true;
                    return;
                }
                if (trackId == 11 && skin.FxRight != null)
                {
                    head = skin.FxRight;
                    longNote = skin.FxRight;
                    isSpecialTrack = true;
                    return;
                }
                if (trackId == 2 && skin.SideLeft != null)
                {
                    head = skin.SideLeft;
                    longNote = skin.SideLeft;
                    isSpecialTrack = true;
                    return;
                }
                if (trackId == 9 && skin.SideRight != null)
                {
                    head = skin.SideRight;
                    longNote = skin.SideRight;
                    isSpecialTrack = true;
                    return;
                }
            }

            int col;
            if (trackId >= 3 && trackId <= 8)
            {
                col = (int)(trackId - 3);
            }
            else
            {
                col = (int)(trackId % 6);
            }

            if (skin.TryGetTrackSprites(6, col, out headEntry, out longEntry))
            {
                head = headEntry != null ? headEntry.Bitmap : null;
                longNote = longEntry != null ? longEntry.Bitmap : head;
            }
        }

        private static string FormatThemeName(RespectVSkinDescriptor descriptor)
        {
            string name = descriptor.DisplayName ?? descriptor.Id;
            if (descriptor.IsEz2On)
            {
                return "EZ2ON: " + name;
            }
            if (descriptor.IsTrilogy)
            {
                return "Trilogy: " + name;
            }
            if (name.StartsWith("RESPECT ", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring("RESPECT ".Length).Trim();
            }
            return "Respect V: " + name;
        }
    }
}
