using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using DJMaxEditor.Controls.Editor;
using DJMaxEditor.Controls.Editor.Renderers;
using DJMaxEditor.Controls.Editor.Renderers.Events;
using DJMaxEditor.Controls.VerticalEditor;
using DJMaxEditor.DJMax;
using DJMaxEditor.Editor;
using DJMaxEditor.Files.FormatDetection;
using DJMaxEditor.Modes;
using DJMaxEditor.Preview;
using DJMaxEditor.UI;

namespace DJMaxEditor.Tests
{
    internal static partial class Program
    {
        private static void RunSkinThemeIntegrationTests()
        {
            Test("TechnikaSpriteCatalog_SkipsReservedSkinFoldersAndFindsRespectVTechnika", () =>
            {
                string tmp = Path.Combine(Path.GetTempPath(), "djme_skin_cat_" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(Path.Combine(tmp, "TechnikaThemes", "Technika2"));
                    Directory.CreateDirectory(Path.Combine(tmp, "RespectV", "Gears", "GearGlory"));
                    Directory.CreateDirectory(Path.Combine(tmp, "UIThemes"));
                    string rvTech = Path.Combine(tmp, "RespectV_Technika2");
                    Directory.CreateDirectory(rvTech);
                    WriteSolidPng(Path.Combine(rvTech, "Note_Basic.png"), 1400, 140, Color.DeepPink);
                    // Even if a reserved folder accidentally contains a png named Note_Basic.png, it must be skipped.
                    WriteSolidPng(Path.Combine(tmp, "RespectV", "Note_Basic.png"), 100, 10, Color.Red);

                    IList<TechnikaSpriteStyle> found = TechnikaSpriteCatalog.ProbeLocalAssetFolders(tmp);
                    AssertTrue(found.Count == 1, $"expected 1 style, got {found.Count}");
                    AssertTrue(found[0].Id == "local:RespectV_Technika2",
                        $"unexpected style id {found[0].Id}");
                }
                finally
                {
                    TryDeleteDirectory(tmp);
                }
            });

            Test("TechnikaStageTheme_CatalogLoadsAndPaintsWithCountdownAndScanline", () =>
            {
                string tmp = Path.Combine(Path.GetTempPath(), "djme_tech_theme_" + Guid.NewGuid().ToString("N"));
                try
                {
                    string themesDir = Path.Combine(tmp, "TechnikaThemes");
                    string t3Dir = Path.Combine(themesDir, "Technika3");
                    string t3StarDir = Path.Combine(themesDir, "Technika3Star");
                    string t2Dir = Path.Combine(themesDir, "Technika2");
                    Directory.CreateDirectory(t3Dir);
                    Directory.CreateDirectory(t3StarDir);
                    Directory.CreateDirectory(t2Dir);
                    File.WriteAllText(Path.Combine(themesDir, "catalog.json"),
                        "{\"themes\":[" +
                        "{\"id\":\"Technika3\",\"displayName\":\"Technika 3 (Pop)\",\"path\":\"Technika3\"}," +
                        "{\"id\":\"Technika3Star\",\"displayName\":\"Technika 3 (Star)\",\"path\":\"Technika3Star\"}," +
                        "{\"id\":\"Technika2\",\"displayName\":\"Technika 2\",\"path\":\"Technika2\"}" +
                        "]}");
                    File.WriteAllText(Path.Combine(t3Dir, "theme.json"),
                        "{\"id\":\"Technika3\",\"displayName\":\"Technika 3 (Pop)\"}");
                    File.WriteAllText(Path.Combine(t3StarDir, "theme.json"),
                        "{\"id\":\"Technika3Star\",\"displayName\":\"Technika 3 (Star)\"," +
                        "\"accentColor\":\"#2058FC\",\"backdropColor\":\"#0D1016\"," +
                        "\"fieldUpperColor\":\"#0A0D13\",\"fieldLowerColor\":\"#0D1119\"," +
                        "\"dividerColor\":\"#222938\"}");
                    File.WriteAllText(Path.Combine(t2Dir, "theme.json"),
                        "{\"id\":\"Technika2\",\"displayName\":\"Technika 2\"}");
                    WriteSolidPng(Path.Combine(t3StarDir, "top_bg.png"), 320, 20, Color.MidnightBlue);
                    WriteSolidPng(Path.Combine(t3StarDir, "scanline_blue.png"), 72, 240, Color.DodgerBlue);
                    WriteSolidPng(Path.Combine(t3StarDir, "scanline_shine.png"), 72, 240, Color.White);
                    WriteSolidPng(Path.Combine(t3StarDir, "count_1.png"), 32, 64, Color.Cyan);
                    WriteSolidPng(Path.Combine(t3StarDir, "count_2.png"), 48, 64, Color.Cyan);
                    WriteSolidPng(Path.Combine(t3StarDir, "count_3.png"), 48, 64, Color.Cyan);
                    WriteSolidPng(Path.Combine(t3StarDir, "energy_bar.png"), 160, 12, Color.DeepSkyBlue);
                    WriteSolidPng(Path.Combine(t3StarDir, "fever_bg.png"), 160, 6, Color.DimGray);
                    WriteSolidPng(Path.Combine(t3StarDir, "fever_bar.png"), 160, 4, Color.Gold);

                    IList<TechnikaStageThemeDescriptor> catalog = TechnikaStageThemeCatalog.Build(tmp);
                    AssertTrue(catalog.Count == 2, $"expected Technika3 + Technika3Star only, got {catalog.Count}");
                    AssertTrue(!catalog.Any(t => t.IsDefault), "STUDIO DEFAULT must not appear when stage themes are installed");
                    AssertTrue(catalog.All(t => t.Id.StartsWith("Technika3", StringComparison.OrdinalIgnoreCase)),
                        "non-Technika 3 stage themes must be excluded");
                    TechnikaStageThemeDescriptor resolved = TechnikaStageThemeCatalog.Resolve("Technika3Star", catalog);
                    AssertTrue(!resolved.IsDefault && resolved.Id == "Technika3Star", "Technika3Star did not resolve");

                    // Missing, legacy "default", non-T3, and unresolvable IDs must default to Technika 3 (Pop).
                    AssertTrue(TechnikaStageThemeCatalog.Resolve("", catalog).Id == "Technika3",
                        "blank stage theme id must default to Technika 3 (Pop)");
                    AssertTrue(TechnikaStageThemeCatalog.Resolve("default", catalog).Id == "Technika3",
                        "legacy default stage theme id must resolve to Technika 3 (Pop)");
                    AssertTrue(TechnikaStageThemeCatalog.Resolve("Technika2", catalog).Id == "Technika3",
                        "removed non-T3 stage theme id must fall back to Technika 3 (Pop)");
                    TechnikaStageThemeDescriptor fallback = TechnikaStageThemeCatalog.Resolve("NoSuchTheme", catalog);
                    AssertTrue(fallback.Id == "Technika3", "unknown stage theme must fall back to Technika 3 (Pop)");

                    // When no TechnikaThemes folder exists at all, catalog still returns safe Default fallback.
                    IList<TechnikaStageThemeDescriptor> emptyCatalog = TechnikaStageThemeCatalog.Build(Path.Combine(tmp, "empty"));
                    AssertTrue(emptyCatalog.Count == 1 && emptyCatalog[0].IsDefault,
                        "empty local assets must keep safe internal fallback");

                    PlayerData model = PreviewModel(ChartFormat.PtffDecrypted, 4);
                    AddPreviewNote(model, 0, 192, 0, 6);
                    AddPreviewNote(model, 1, 240, 0, 6);
                    GameplayPreviewProjection proj = GameplayPreviewProjector.Project(model, GameplayPreviewProfile.Technika);
                    GameplayPreviewFrame countInFrame = proj.CreateRenderableFrameExact(120.0, 120, 1.0);
                    GameplayPreviewFrame activeFrame = proj.CreateRenderableFrameExact(200.0, 200, 1.0);

                    using (var renderer = new TechnikaPlayfieldRenderer())
                    using (var bmp = new Bitmap(640, 400, PixelFormat.Format32bppPArgb))
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        AssertTrue(renderer.SetStageTheme(resolved), "SetStageTheme should report change");
                        AssertTrue(renderer.StageThemeId == "Technika3Star", "StageThemeId mismatch");
                        renderer.Paint(g, new RectangleF(0, 0, 640, 400), proj, countInFrame);
                        renderer.Paint(g, new RectangleF(0, 0, 640, 400), proj, activeFrame);

                        // Switch back to Studio Default cleanly.
                        AssertTrue(renderer.SetStageTheme(TechnikaStageThemeDescriptor.Default), "reset to default failed");
                        renderer.Paint(g, new RectangleF(0, 0, 640, 400), proj, activeFrame);
                    }
                }
                finally
                {
                    // Proves loaded bitmaps are unpinned and disposed cleanly (delete would fail if locked).
                    TryDeleteDirectory(tmp);
                }
            });

            Test("TechnikaPlayfieldRenderer_HoldAndRepeatTrailsRenderContinuouslyWithoutHalfCutoff", () =>
            {
                // Regression: stretching 1px-wide cached trail/run strips with NearestNeighbor
                // and no WrapMode.TileFlipXY clipped the right 50% of every blue hold bar
                // (leaving a huge gap on lower-half flipped holds and detached end caps on upper-half
                // holds) and clipped the right 50% of every horizontal purple repeat rail.
                PlayerData model = PreviewModel(ChartFormat.PtffDecrypted, 4);
                // Scan 1 (top half, left-to-right, pulses 192..384):
                // Lane 0: blue LongHoldNote spanning 25%..85% of scan 1 (ticks 240..355).
                AddPreviewNote(model, 0, 240, (byte)EventAttribute.LongHoldNote, 115);
                // Lane 2: purple Repeat series spanning 25%..85% of scan 1 (ticks 240..355).
                AddPreviewNote(model, 2, 240, (byte)EventAttribute.RepeatNote, 6);
                AddPreviewNote(model, 2, 355, (byte)EventAttribute.RepeatNoteEnd, 6);
                // Scan 2 (bottom half, right-to-left, pulses 384..576):
                // Lane 1: blue LongHoldNote spanning 20%..80% of scan 2 (ticks 422..537).
                AddPreviewNote(model, 1, 422, (byte)EventAttribute.LongHoldNote, 115);
                // Lane 3: purple Repeat series spanning 20%..80% of scan 2 (ticks 422..537).
                AddPreviewNote(model, 3, 422, (byte)EventAttribute.RepeatNote, 6);
                AddPreviewNote(model, 3, 537, (byte)EventAttribute.RepeatNoteEnd, 6);

                GameplayPreviewProjection proj = GameplayPreviewProjector.Project(model, GameplayPreviewProfile.Technika);
                // Tick 210 puts scan 1 (top) active and scan 2 (bottom) in Prepare on screen together.
                GameplayPreviewFrame frame = proj.CreateRenderableFrameExact(210.0, 210, 1.0);

                var viewport = new RectangleF(0, 0, 640, 400);
                TechnikaPlayfieldFit fit = TechnikaPlayfieldMetrics.Fit(viewport.Width, viewport.Height);
                var packaged = new TechnikaSpriteStyle(TechnikaSpriteStyle.PackagedId, "PACKAGED", null);

                using (var renderer = new TechnikaPlayfieldRenderer())
                using (var bmp = new Bitmap(640, 400, PixelFormat.Format32bppPArgb))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    renderer.SetSpriteStyle(packaged);
                    renderer.Paint(g, viewport, proj, frame);

                    double inset = TechnikaPlayfieldMetrics.LaneInset;
                    double marginL = TechnikaPlayfieldMetrics.NoteMarginLeft;
                    double marginR = TechnikaPlayfieldMetrics.NoteMarginRight;
                    Func<int, bool, int> laneCenterY = (lane, top) =>
                    {
                        double localY = inset + ((1.0 - (2.0 * inset)) * (lane + 0.5) / 4.0);
                        double normY = top ? localY / 2.0 : 0.5 + (localY / 2.0);
                        return (int)Math.Round(fit.NoteY(normY, top));
                    };
                    Func<double, bool, int> scanFracX = (frac, rightward) =>
                    {
                        double normX = rightward
                            ? marginL + ((marginR - marginL) * frac)
                            : marginR - ((marginR - marginL) * frac);
                        return (int)Math.Round(fit.NoteX(normX));
                    };
                    Func<int, int, int> maxBrightnessNear = (cx, cy) =>
                    {
                        int best = 0;
                        for (int dy = -3; dy <= 3; dy++)
                        {
                            Color c = bmp.GetPixel(cx, cy + dy);
                            int lum = Math.Max(c.R, Math.Max(c.G, c.B));
                            if (lum > best) best = lum;
                        }
                        return best;
                    };

                    // Sample at 35%, 50%, 65%, 75% along every span — the old 50% bug left
                    // the right half (65%, 75% on top; 25%, 35% on bottom) completely dark (< 45).
                    int topHoldY = laneCenterY(0, true);
                    int topRepY = laneCenterY(2, true);
                    int botHoldY = laneCenterY(1, false);
                    int botRepY = laneCenterY(3, false);

                    foreach (double frac in new[] { 0.42, 0.55, 0.68, 0.76 })
                    {
                        int xTop = scanFracX(frac, true);
                        AssertTrue(maxBrightnessNear(xTop, topHoldY) > 90,
                            $"top-half blue hold missing pixels at frac={frac:0.00} (x={xTop}, y={topHoldY})");
                        AssertTrue(maxBrightnessNear(xTop, topRepY) > 75,
                            $"top-half purple repeat rail missing pixels at frac={frac:0.00} (x={xTop}, y={topRepY})");
                    }
                    foreach (double frac in new[] { 0.34, 0.46, 0.60, 0.70 })
                    {
                        int xBot = scanFracX(frac, false);
                        AssertTrue(maxBrightnessNear(xBot, botHoldY) > 70,
                            $"bottom-half flipped blue hold missing pixels at frac={frac:0.00} (x={xBot}, y={botHoldY})");
                        AssertTrue(maxBrightnessNear(xBot, botRepY) > 65,
                            $"bottom-half flipped purple repeat rail missing pixels at frac={frac:0.00} (x={xBot}, y={botRepY})");
                    }
                }
            });

            Test("RespectVSkinCatalog_AndVsrgRenderer_PaintWithOfficialSkinsAndVectorFallback", () =>
            {
                string tmp = Path.Combine(Path.GetTempPath(), "djme_rv_skins_" + Guid.NewGuid().ToString("N"));
                try
                {
                    BuildSyntheticRespectVSkinPack(tmp);

                    RespectVSkinCatalog cat = RespectVSkinCatalog.Build(tmp);
                    AssertTrue(cat.HasAnyOfficialSkins, "catalog should report official skins present");
                    AssertTrue(cat.Gears.Any(d => d.Id == "GearGlory"), "GearGlory missing from catalog");
                    AssertTrue(cat.Notes.Any(d => d.Id == "NoteDefault"), "NoteDefault missing from catalog");
                    AssertTrue(cat.Coolbombs.Any(d => d.Id == "CoolbombDefault"), "CoolbombDefault missing");
                    AssertTrue(cat.Judgements.Any(d => d.Id == "JudgementDefault"), "JudgementDefault missing");
                    AssertTrue(cat.Combos.Any(d => d.Id == "ComboDefault"), "ComboDefault missing");

                    // AUTO resolves to preferred default; VECTOR resolves to Vector.
                    AssertTrue(cat.ResolveConcrete(RespectVSkinKind.Gear, "auto", VsrgGameStyle.DjmaxRespectV).Id == "GearGlory",
                        "AUTO gear must pick GearGlory");
                    AssertTrue(cat.ResolveConcrete(RespectVSkinKind.Gear, "vector", VsrgGameStyle.DjmaxRespectV).IsVector,
                        "VECTOR gear must resolve to Vector");

                    PlayerData chart = CreateSyntheticRespectVChart();
                    using (var renderer = new VsrgPlayfieldRenderer())
                    using (var bmp = new Bitmap(520, 640, PixelFormat.Format32bppPArgb))
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        renderer.Skins.SetGear(cat.ResolveConcrete(RespectVSkinKind.Gear, "GearGlory", VsrgGameStyle.DjmaxRespectV));
                        renderer.Skins.SetNote(cat.ResolveConcrete(RespectVSkinKind.Note, "NoteDefault", VsrgGameStyle.DjmaxRespectV));
                        renderer.Skins.SetCoolbomb(cat.ResolveConcrete(RespectVSkinKind.Coolbomb, "CoolbombDefault", VsrgGameStyle.DjmaxRespectV));
                        renderer.Skins.SetJudgement(cat.ResolveConcrete(RespectVSkinKind.Judgement, "JudgementDefault", VsrgGameStyle.DjmaxRespectV));
                        renderer.Skins.SetCombo(cat.ResolveConcrete(RespectVSkinKind.Combo, "ComboDefault", VsrgGameStyle.DjmaxRespectV));

                        AssertTrue(renderer.Skins.Gear != null, "Gear skin failed to load");
                        AssertTrue(renderer.Skins.Note != null, "Note skin failed to load");
                        AssertTrue(renderer.Skins.Coolbomb != null, "Coolbomb skin failed to load");
                        AssertTrue(renderer.Skins.Judgement != null, "Judgement skin failed to load");
                        AssertTrue(renderer.Skins.Combo != null, "Combo skin failed to load");

                        foreach (int keys in new[] { 4, 5, 6, 8 })
                        {
                            renderer.SetProjection(VsrgPlayfieldProjection.Build(chart, VsrgGameStyle.DjmaxRespectV, keys));
                            // Paint at tick 52 (right after first note hit, mid-LN hold, coolbomb + combo + judgement active).
                            renderer.Paint(new GameplayPreviewRenderContext(g, new RectangleF(0, 0, 520, 640), 52.0, null, false));
                        }

                        // Switch every slot back to VECTOR fallback and verify clean painting.
                        renderer.Skins.SetGear(RespectVSkinDescriptor.Vector);
                        renderer.Skins.SetNote(RespectVSkinDescriptor.Vector);
                        renderer.Skins.SetCoolbomb(RespectVSkinDescriptor.Vector);
                        renderer.Skins.SetJudgement(RespectVSkinDescriptor.Vector);
                        renderer.Skins.SetCombo(RespectVSkinDescriptor.Vector);
                        AssertTrue(renderer.Skins.Gear == null && renderer.Skins.Note == null,
                            "Vector fallback must clear bitmap skins");
                        renderer.Paint(new GameplayPreviewRenderContext(g, new RectangleF(0, 0, 520, 640), 52.0, null, false));
                    }
                }
                finally
                {
                    TryDeleteDirectory(tmp);
                }
            });

            Test("LaneGuide_AutoDetectsRespectV4B5B6B8BTechnikaTrilogyCyclonAndBms", () =>
            {
                // Respect V 4B (tracks 3..6)
                PlayerData rv4 = PreviewModel(ChartFormat.TrailerRespectV, 13);
                for (uint t = 3; t <= 6; t++) AddPreviewNote(rv4, t, 48, 0, 6);
                AssertTrue(ZonesRenderer.ResolveAutoZoneName(rv4) == "Respect V 4B",
                    $"expected Respect V 4B, got {ZonesRenderer.ResolveAutoZoneName(rv4)}");

                // Respect V 5B (tracks 3..7)
                PlayerData rv5 = PreviewModel(ChartFormat.TrailerRespectV, 13);
                for (uint t = 3; t <= 7; t++) AddPreviewNote(rv5, t, 48, 0, 6);
                AssertTrue(ZonesRenderer.ResolveAutoZoneName(rv5) == "Respect V 5B",
                    $"expected Respect V 5B, got {ZonesRenderer.ResolveAutoZoneName(rv5)}");

                // Respect V 6B (tracks 3..8)
                PlayerData rv6 = PreviewModel(ChartFormat.TrailerRespectV, 13);
                for (uint t = 3; t <= 8; t++) AddPreviewNote(rv6, t, 48, 0, 6);
                AssertTrue(ZonesRenderer.ResolveAutoZoneName(rv6) == "Respect V 6B",
                    $"expected Respect V 6B, got {ZonesRenderer.ResolveAutoZoneName(rv6)}");

                // Respect V 8B (tracks 3..8 + FX 10,11)
                PlayerData rv8 = CreateSyntheticRespectVChart();
                AssertTrue(ZonesRenderer.ResolveAutoZoneName(rv8) == "Respect V 8B",
                    $"expected Respect V 8B, got {ZonesRenderer.ResolveAutoZoneName(rv8)}");

                // Technika .pt & .tech
                PlayerData techPt = PreviewModel(ChartFormat.PtffDecrypted, 8);
                AddPreviewNote(techPt, 0, 48, 0, 6);
                AddPreviewNote(techPt, 1, 96, (byte)EventAttribute.PressNote, 6);
                AssertTrue(ZonesRenderer.ResolveAutoZoneName(techPt) == "Technika",
                    $"expected Technika for PTFF, got {ZonesRenderer.ResolveAutoZoneName(techPt)}");

                // Trilogy 6K .pt (tracks 3..8 without Technika attributes)
                PlayerData tri6 = PreviewModel(ChartFormat.PtffDecrypted, 13);
                for (uint t = 3; t <= 8; t++) AddPreviewNote(tri6, t, 48, 0, 6);
                AssertTrue(ZonesRenderer.ResolveAutoZoneName(tri6) == "Trilogy 6 keys",
                    $"expected Trilogy 6 keys, got {ZonesRenderer.ResolveAutoZoneName(tri6)}");

                // Cyclon & BMS
                AssertTrue(ZonesRenderer.ResolveAutoZoneName(PreviewModel(ChartFormat.CyclonXml, 8)) == "Cyclon",
                    "Cyclon XML must select Cyclon");
                AssertTrue(ZonesRenderer.ResolveAutoZoneName(PreviewModel(ChartFormat.BmsClassic, 8)) == "Default",
                    "BMS must select Default");

                // ZonesRenderer registers all four Respect V lane guides
                var zr = new ZonesRenderer();
                string[] zoneNames = zr.Themes.Select(z => z.GetName()).ToArray();
                AssertTrue(zoneNames.Contains("Respect V 4B") &&
                    zoneNames.Contains("Respect V 5B") &&
                    zoneNames.Contains("Respect V 6B") &&
                    zoneNames.Contains("Respect V 8B"),
                    "Respect V 4B/5B/6B/8B lane guides missing from ZonesRenderer");
            });

            Test("DeployedLocalAssets_SmokeTestIfPresent", () =>
            {
                string editorDebugLocal = Path.GetFullPath(Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "..", "..", "..", "DJMaxEditor", "bin", "Debug", "LocalAssets"));
                if (!Directory.Exists(editorDebugLocal))
                {
                    return;
                }

                // Deployed authentic DJMAX Technika 3 MainGame tree (26 note sets + CoolBomb bursts)
                string deployedT3 = Path.Combine(editorDebugLocal, "Technika3");
                if (Directory.Exists(deployedT3))
                {
                    IList<TechnikaSpriteStyle> t3Styles = TechnikaSpriteCatalog.Build(deployedT3);
                    int t3Count = t3Styles.Count(s => s.Id.StartsWith("t3:", StringComparison.OrdinalIgnoreCase));
                    AssertTrue(t3Count >= 26, $"expected 26 Technika 3 note sets, got {t3Count}");
                    IList<TechnikaSpriteStyle> editorT3Skins = TechnikaSpriteCatalog.BuildEditorSkinStyles(t3Styles);
                    AssertTrue(editorT3Skins.Count >= 13 &&
                        editorT3Skins.Any(s => s.SkinName == "Rainbow") &&
                        editorT3Skins.Any(s => s.SkinName == "NB Ranger") &&
                        editorT3Skins.Any(s => s.SkinName == "Animal"),
                        "deployed Technika 3 editor skins missing official skin names");
                    TechnikaSpriteStyle autoResolved = TechnikaSpriteCatalog.Resolve(TechnikaSpriteStyle.AutoId, t3Styles);
                    AssertTrue(autoResolved != null && autoResolved.Id == "t3:star:0",
                        $"AUTO must resolve to authentic Technika 3 (t3:star:0), got {autoResolved?.Id}");
                    using (TechnikaNoteSprites t3Sprites = TechnikaNoteSprites.ForStyle(autoResolved))
                    {
                        AssertTrue(t3Sprites.UsesLocalAssets, "T3 Star: Technika 3 should load local arcade sprites");
                        AssertTrue(t3Sprites.For(GameplayPreviewNoteKind.Basic) != null, "T3 Basic note missing");
                        AssertTrue(t3Sprites.For(GameplayPreviewNoteKind.ChainHead) != null, "T3 ChainHead missing");
                        AssertTrue(t3Sprites.For(GameplayPreviewNoteKind.RepeatHead) != null, "T3 RepeatHead missing");
                        AssertTrue(t3Sprites.Ring != null, "T3 note_circle ring missing");
                        AssertTrue(t3Sprites.CoolBomb != null, "T3 CoolBomb burst missing");
                    }
                }

                // Technika stage themes (Technika 3 Pop/Star/Club only — no STUDIO DEFAULT or non-T3 themes)
                IList<TechnikaStageThemeDescriptor> stageThemes = TechnikaStageThemeCatalog.Build(editorDebugLocal);
                AssertTrue(stageThemes.Count == 3, $"expected exactly 3 Technika 3 stage themes, got {stageThemes.Count}");
                AssertTrue(!stageThemes.Any(t => t.IsDefault), "deployed stage themes must omit STUDIO DEFAULT");
                AssertTrue(stageThemes.All(t => t.Id.StartsWith("Technika3", StringComparison.OrdinalIgnoreCase)),
                    "deployed stage themes must contain only Technika 3 themes");
                AssertTrue(stageThemes[0].Id == "Technika3", $"first stage theme should be Technika 3 (Pop), got {stageThemes[0].Id}");
                AssertTrue(TechnikaStageThemeCatalog.Resolve("default", stageThemes).Id == "Technika3",
                    "default stage theme must resolve to Technika 3 (Pop)");
                using (TechnikaStageTheme t3 = TechnikaStageTheme.Load(TechnikaStageThemeCatalog.Resolve("Technika3", stageThemes)))
                {
                    AssertTrue(t3 != null && t3.IsTechnika3Arcade && t3.TopBg != null &&
                        t3.GrooveBarFrames != null && t3.GrooveBarFrames.Length == 18 &&
                        t3.SidebarFrames != null && t3.SidebarFrames.Length == 10 &&
                        t3.JudgeMax != null && t3.HasComboArt,
                        "deployed Technika3 arcade stage theme missing expected HUD/combo/judgement bitmaps");
                }
                using (TechnikaStageTheme t3Star = TechnikaStageTheme.Load(TechnikaStageThemeCatalog.Resolve("Technika3Star", stageThemes)))
                {
                    AssertTrue(t3Star != null && t3Star.IsTechnika3Arcade && t3Star.TopBg != null,
                        "deployed Technika3Star stage theme missing expected bitmaps");
                }

                // Respect V catalog + real paint smoke test
                RespectVSkinCatalog rv = RespectVSkinCatalog.Build(editorDebugLocal);
                AssertTrue(rv.Gears.Count >= 90, $"expected 90+ gears, got {rv.Gears.Count - 2}");
                AssertTrue(rv.Notes.Count >= 80, $"expected 80+ notes, got {rv.Notes.Count - 2}");
                AssertTrue(rv.Coolbombs.Count >= 80, $"expected 80+ coolbombs, got {rv.Coolbombs.Count - 2}");
                AssertTrue(rv.Judgements.Count >= 20, $"expected 20+ judgements, got {rv.Judgements.Count - 2}");
                AssertTrue(rv.Combos.Count >= 20, $"expected 20+ combos, got {rv.Combos.Count - 2}");

                RespectVSkinDescriptor autoGear = rv.ResolveConcrete(RespectVSkinKind.Gear, "auto", VsrgGameStyle.DjmaxRespectV);
                RespectVSkinDescriptor autoNote = rv.ResolveConcrete(RespectVSkinKind.Note, "auto", VsrgGameStyle.DjmaxRespectV);
                RespectVSkinDescriptor autoCb = rv.ResolveConcrete(RespectVSkinKind.Coolbomb, "auto", VsrgGameStyle.DjmaxRespectV);
                RespectVSkinDescriptor autoJudge = rv.ResolveConcrete(RespectVSkinKind.Judgement, "auto", VsrgGameStyle.DjmaxRespectV);
                RespectVSkinDescriptor autoCombo = rv.ResolveConcrete(RespectVSkinKind.Combo, "auto", VsrgGameStyle.DjmaxRespectV);
                AssertTrue(autoGear.Id == "GearSteam01", $"Respect V AUTO gear should be GearSteam01, got {autoGear.Id}");
                AssertTrue(autoNote.Id == "NoteDefault", $"Respect V AUTO note should be NoteDefault, got {autoNote.Id}");
                AssertTrue(autoCb.Id == "CoolbombDefault", $"Respect V AUTO coolbomb should be CoolbombDefault, got {autoCb.Id}");
                AssertTrue(autoJudge.Id == "JudgementDefault", $"Respect V AUTO judgement should be JudgementDefault, got {autoJudge.Id}");
                AssertTrue(autoCombo.Id == "ComboDefault", $"Respect V AUTO combo should be ComboDefault, got {autoCombo.Id}");

                // Coordinated full-set resolution for top toolbar Skin picker
                var setDefault = rv.ResolveFullSetForTheme("NoteDefault");
                AssertTrue(setDefault.GearId == "GearSteam01" && setDefault.NoteId == "NoteDefault" &&
                    setDefault.CoolbombId == "CoolbombDefault" && setDefault.JudgementId == "JudgementDefault" &&
                    setDefault.ComboId == "ComboDefault", "NoteDefault full set mismatch");
                var setArcaea = rv.ResolveFullSetForTheme("NoteArcaea");
                AssertTrue(setArcaea.GearId == "GearArcaea" && setArcaea.NoteId == "NoteArcaea" &&
                    setArcaea.CoolbombId == "CoolbombArcaea" && setArcaea.JudgementId == "JudgementArcaea" &&
                    setArcaea.ComboId == "combo_arcaea", "NoteArcaea full set mismatch");
                var setS11 = rv.ResolveFullSetForTheme("NoteS11");
                AssertTrue(setS11.GearId == "GearS11" && setS11.NoteId == "NoteS11" &&
                    setS11.CoolbombId == "CoolbombS11" && setS11.JudgementId == "JudgementDiein" &&
                    setS11.ComboId == "GearFontDiein", "NoteS11 full set mismatch");
                var setBlueArchive = rv.ResolveFullSetForTheme("NoteBlueArchive");
                AssertTrue(setBlueArchive.GearId == "GearBlueArchive" && setBlueArchive.NoteId == "NoteBlueArchive" &&
                    setBlueArchive.CoolbombId == "CoolbombBlueArchive" && setBlueArchive.JudgementId == "JudgementDefault" &&
                    setBlueArchive.ComboId == "ComboDefault", "NoteBlueArchive full set mismatch");
                var setEz2C = rv.ResolveFullSetForTheme("NoteEz2OnC");
                AssertTrue(setEz2C.GearId == "GearEz2On" && setEz2C.NoteId == "NoteEz2OnC" &&
                    setEz2C.CoolbombId == "CoolbombEz2OnC" && setEz2C.JudgementId == "JudgementEz2On" &&
                    setEz2C.ComboId == "ComboEz2On", "NoteEz2OnC full set mismatch");
                var setLegacy = rv.ResolveFullSetForTheme("NoteLegacy");
                AssertTrue(setLegacy.GearId == "GearLgc" && setLegacy.NoteId == "NoteLegacy" &&
                    setLegacy.CoolbombId == "CoolbombLegacy", "NoteLegacy full set mismatch");
                var setTap = rv.ResolveFullSetForTheme("NoteTapsonic");
                AssertTrue(setTap.GearId == "GearTapsonic1" && setTap.NoteId == "NoteTapsonic" &&
                    setTap.CoolbombId == "CoolbombTapsonic", "NoteTapsonic full set mismatch");
                var setP1 = rv.ResolveFullSetForTheme("NoteP1");
                AssertTrue(setP1.GearId == "GearP1" && setP1.ComboId == "ComboPortable1", "NoteP1 full set mismatch");
                bool hasTrilogyAssets = Directory.Exists(Path.Combine(editorDebugLocal, "Trilogy"));
                var setTrilogy = rv.ResolveFullSetForTheme("Trilogy");
                AssertTrue(setTrilogy.GearId == (hasTrilogyAssets ? "TrilogyGear_01" : "GearTrilogy"),
                    $"Trilogy full set mismatch: got {setTrilogy.GearId}");
                var setReset = rv.ResolveFullSetForTheme("Default");
                AssertTrue(setReset.GearId == "auto" && setReset.NoteId == "auto", "Default should reset to auto");
                var setTechnikaTouch = rv.ResolveFullSetForTheme("Technika");
                AssertTrue(setTechnikaTouch.GearId == "auto" && setTechnikaTouch.NoteId == "auto" &&
                    setTechnikaTouch.CoolbombId == "auto" && setTechnikaTouch.TechnikaStageThemeId == "Technika3",
                    "Built-in Technika touch theme must not hijack VSRG preview to Respect V Technika 3 skin");

                RespectVSkinDescriptor rvTech3 = rv.ResolveConcrete(RespectVSkinKind.Note, "NoteTechnika3", VsrgGameStyle.DjmaxRespectV);
                AssertTrue(autoNote.PickerDisplayName == "Respect V: Default",
                    $"Respect V picker label should have Respect V prefix, got {autoNote.PickerDisplayName}");
                if (rvTech3.HasAssetDirectory)
                {
                    AssertTrue(rvTech3.PickerDisplayName.StartsWith("Respect V: ", StringComparison.Ordinal),
                        $"Respect V Technika 3 picker label must be prefixed with Respect V:, got {rvTech3.PickerDisplayName}");
                }

                PlayerData chart = CreateSyntheticRespectVChart();
                using (var renderer = new VsrgPlayfieldRenderer())
                using (var bmp = new Bitmap(600, 720, PixelFormat.Format32bppPArgb))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    renderer.Skins.SetGear(autoGear);
                    renderer.Skins.SetNote(autoNote);
                    renderer.Skins.SetCoolbomb(autoCb);
                    renderer.Skins.SetJudgement(autoJudge);
                    renderer.Skins.SetCombo(autoCombo);
                    renderer.SetProjection(VsrgPlayfieldProjection.Build(chart, VsrgGameStyle.DjmaxRespectV, 6));
                    renderer.Paint(new GameplayPreviewRenderContext(g, new RectangleF(0, 0, 600, 720), 52.0, null, false));
                    // Second paint exercises cached static underlay/overlay/coolbomb/note fast path.
                    renderer.Paint(new GameplayPreviewRenderContext(g, new RectangleF(0, 0, 600, 720), 54.0, null, false));
                }

                // Deployed EZ2ON REBOOT : R skins under LocalAssets\Ez2On
                string deployedEz2On = Path.Combine(editorDebugLocal, "Ez2On");
                if (Directory.Exists(deployedEz2On))
                {
                    int ezGears = rv.Gears.Count(d => d.IsEz2On);
                    int ezNotes = rv.Notes.Count(d => d.IsEz2On);
                    int ezCbs = rv.Coolbombs.Count(d => d.IsEz2On);
                    int ezJudges = rv.Judgements.Count(d => d.IsEz2On);
                    int ezCombos = rv.Combos.Count(d => d.IsEz2On);
                    AssertTrue(ezGears >= 50, $"expected 50+ EZ2ON gears, got {ezGears}");
                    AssertTrue(ezNotes >= 45, $"expected 45+ EZ2ON notes, got {ezNotes}");
                    AssertTrue(ezCbs >= 45, $"expected 45+ EZ2ON coolbombs, got {ezCbs}");
                    AssertTrue(ezJudges >= 50, $"expected 50+ EZ2ON judgements, got {ezJudges}");
                    AssertTrue(ezCombos >= 50, $"expected 50+ EZ2ON combos, got {ezCombos}");

                    // Ez2On folder must never leak into Technika sprite catalog
                    IList<TechnikaSpriteStyle> probed = TechnikaSpriteCatalog.ProbeLocalAssetFolders(editorDebugLocal);
                    AssertTrue(!probed.Any(s => s.Id.IndexOf("Ez2On", StringComparison.OrdinalIgnoreCase) >= 0),
                        "LocalAssets\\Ez2On must be skipped by TechnikaSpriteCatalog");

                    // AUTO for VsrgGameStyle.Ez2OnReboot prefers native EZ2ON REBOOT : R default pack
                    AssertTrue(rv.ResolveConcrete(RespectVSkinKind.Gear, "auto", VsrgGameStyle.Ez2OnReboot).Id == "Ez2OnGear_ez2on",
                        "EZ2ON AUTO gear should resolve to Ez2OnGear_ez2on");
                    AssertTrue(rv.ResolveConcrete(RespectVSkinKind.Note, "auto", VsrgGameStyle.Ez2OnReboot).Id == "Ez2OnNote_ez2on",
                        "EZ2ON AUTO note should resolve to Ez2OnNote_ez2on");
                    AssertTrue(rv.ResolveConcrete(RespectVSkinKind.Coolbomb, "auto", VsrgGameStyle.Ez2OnReboot).Id == "Ez2OnCoolbomb_ez2on",
                        "EZ2ON AUTO coolbomb should resolve to Ez2OnCoolbomb_ez2on");
                    AssertTrue(rv.ResolveConcrete(RespectVSkinKind.Judgement, "auto", VsrgGameStyle.Ez2OnReboot).Id == "Ez2OnJudgement_ez2on",
                        "EZ2ON AUTO judgement should resolve to Ez2OnJudgement_ez2on");
                    AssertTrue(rv.ResolveConcrete(RespectVSkinKind.Combo, "auto", VsrgGameStyle.Ez2OnReboot).Id == "Ez2OnCombo_ez2on",
                        "EZ2ON AUTO combo should resolve to Ez2OnCombo_ez2on");

                    // Full-set coordination for direct EZ2ON themes and note-to-gear aliases
                    var ezDirect = rv.ResolveFullSetForTheme("Ez2OnNote_evolve");
                    AssertTrue(ezDirect.GearId == "Ez2OnGear_evolve" && ezDirect.NoteId == "Ez2OnNote_evolve" &&
                        ezDirect.CoolbombId == "Ez2OnCoolbomb_evolve" && ezDirect.JudgementId == "Ez2OnJudgement_evolve" &&
                        ezDirect.ComboId == "Ez2OnCombo_evolve", "Ez2OnNote_evolve full set mismatch");

                    var ezAlias = rv.ResolveFullSetForTheme("Ez2OnNote_azure3x");
                    AssertTrue(ezAlias.GearId == "Ez2OnGear_azureexpression" && ezAlias.NoteId == "Ez2OnNote_azure3x" &&
                        ezAlias.CoolbombId == "Ez2OnCoolbomb_azure3x" && ezAlias.JudgementId == "Ez2OnJudgement_azureexpression" &&
                        ezAlias.ComboId == "Ez2OnCombo_azureexpression", "Ez2OnNote_azure3x alias full set mismatch");

                    var ezClassic = rv.ResolveFullSetForTheme("Ez2OnNote_classic");
                    AssertTrue(ezClassic.GearId == "Ez2OnGear_ez2on" && ezClassic.NoteId == "Ez2OnNote_classic" &&
                        ezClassic.CoolbombId == "Ez2OnCoolbomb_classic", "Ez2OnNote_classic full set mismatch");

                    // Display name formatting for EZ2ON Note Event Renderer
                    RespectVSkinDescriptor ezNoteDesc = rv.ResolveConcrete(RespectVSkinKind.Note, "Ez2OnNote_ez2on", VsrgGameStyle.Ez2OnReboot);
                    var ezEvRenderer = new RespectVNoteEventRenderer(ezNoteDesc);
                    AssertTrue(ezEvRenderer.GetName() == "EZ2ON: EZ2ON",
                        $"unexpected EZ2ON note theme name: {ezEvRenderer.GetName()}");
                    AssertTrue(ezNoteDesc.PickerDisplayName == "EZ2ON: EZ2ON",
                        $"unexpected EZ2ON picker label: {ezNoteDesc.PickerDisplayName}");

                    // Paint EZ2ON 4K/5K/6K/8K with native 410px lane width & 8-column sprites
                    PlayerData ezChart = PreviewModel(ChartFormat.Ez2OnEzff, 12);
                    ezChart.Tempo = 150f;
                    ezChart.HeaderEndTick = 768;
                    for (uint t = 3; t <= 10; t++)
                    {
                        AddPreviewNote(ezChart, t, 48 + (int)(t - 3) * 6, 0, 6);
                        if (t == 3 || t == 6 || t == 10)
                        {
                            AddPreviewNote(ezChart, t, 48, 0, 48);
                        }
                    }

                    using (var renderer = new VsrgPlayfieldRenderer())
                    using (var bmp = new Bitmap(600, 720, PixelFormat.Format32bppPArgb))
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        renderer.Skins.SetGear(rv.ResolveConcrete(RespectVSkinKind.Gear, "Ez2OnGear_nightfall", VsrgGameStyle.Ez2OnReboot));
                        renderer.Skins.SetNote(rv.ResolveConcrete(RespectVSkinKind.Note, "Ez2OnNote_evolve", VsrgGameStyle.Ez2OnReboot));
                        renderer.Skins.SetCoolbomb(rv.ResolveConcrete(RespectVSkinKind.Coolbomb, "Ez2OnCoolbomb_evolve", VsrgGameStyle.Ez2OnReboot));
                        renderer.Skins.SetJudgement(rv.ResolveConcrete(RespectVSkinKind.Judgement, "Ez2OnJudgement_nightfall", VsrgGameStyle.Ez2OnReboot));
                        renderer.Skins.SetCombo(rv.ResolveConcrete(RespectVSkinKind.Combo, "Ez2OnCombo_nightfall", VsrgGameStyle.Ez2OnReboot));

                        AssertTrue(renderer.Skins.Gear != null && Math.Abs(renderer.Skins.Gear.LaneWidth - 410f) < 0.5f,
                            "EZ2ON gear must load with 410px native laneWidth");
                        AssertTrue(renderer.Skins.Note != null, "EZ2ON note skin failed to load");
                        RespectVNoteSpriteEntry s0, l0, s7, l7;
                        AssertTrue(renderer.Skins.Note.TryGetTrackSprites(8, 0, out s0, out l0) &&
                            renderer.Skins.Note.TryGetTrackSprites(8, 7, out s7, out l7) &&
                            s0 != null && s7 != null && l0 != null,
                            "EZ2ON 8K note skin must provide all 8 columns including green side keys and long notes");

                        foreach (int keys in new[] { 4, 5, 6, 8 })
                        {
                            renderer.SetProjection(VsrgPlayfieldProjection.Build(ezChart, VsrgGameStyle.Ez2OnReboot, keys));
                            renderer.Paint(new GameplayPreviewRenderContext(g, new RectangleF(0, 0, 600, 720), 52.0, null, false));
                        }
                    }
                    RespectVEditorNoteSkinCache.Clear();
                }

                // Deployed DJMax Trilogy skins under LocalAssets\Trilogy
                string deployedTrilogy = Path.Combine(editorDebugLocal, "Trilogy");
                if (Directory.Exists(deployedTrilogy))
                {
                    int triGears = rv.Gears.Count(d => d.IsTrilogy);
                    int triNotes = rv.Notes.Count(d => d.IsTrilogy);
                    int triCbs = rv.Coolbombs.Count(d => d.IsTrilogy);
                    int triJudges = rv.Judgements.Count(d => d.IsTrilogy);
                    int triCombos = rv.Combos.Count(d => d.IsTrilogy);
                    AssertTrue(triGears == 20, $"expected 20 Trilogy gears, got {triGears}");
                    AssertTrue(triNotes == 30, $"expected 30 Trilogy notes, got {triNotes}");
                    AssertTrue(triCbs == 30, $"expected 30 Trilogy coolbombs, got {triCbs}");
                    AssertTrue(triJudges >= 1, $"expected 1+ Trilogy judgement, got {triJudges}");
                    AssertTrue(triCombos >= 1, $"expected 1+ Trilogy combo, got {triCombos}");

                    IList<TechnikaSpriteStyle> probedTri = TechnikaSpriteCatalog.ProbeLocalAssetFolders(editorDebugLocal);
                    AssertTrue(!probedTri.Any(s => s.Id.IndexOf("Trilogy", StringComparison.OrdinalIgnoreCase) >= 0),
                        "LocalAssets\\Trilogy must be skipped by TechnikaSpriteCatalog");

                    AssertTrue(rv.ResolveConcrete(RespectVSkinKind.Gear, "auto", VsrgGameStyle.DjmaxTrilogy).Id == "TrilogyGear_01",
                        "Trilogy AUTO gear should resolve to TrilogyGear_01");
                    AssertTrue(rv.ResolveConcrete(RespectVSkinKind.Note, "auto", VsrgGameStyle.DjmaxTrilogy).Id == "TrilogyNote_01",
                        "Trilogy AUTO note should resolve to TrilogyNote_01");
                    AssertTrue(rv.ResolveConcrete(RespectVSkinKind.Coolbomb, "auto", VsrgGameStyle.DjmaxTrilogy).Id == "TrilogyCoolbomb_01",
                        "Trilogy AUTO coolbomb should resolve to TrilogyCoolbomb_01");
                    AssertTrue(rv.ResolveConcrete(RespectVSkinKind.Judgement, "auto", VsrgGameStyle.DjmaxTrilogy).Id == "TrilogyJudgement_default",
                        "Trilogy AUTO judgement should resolve to TrilogyJudgement_default");
                    AssertTrue(rv.ResolveConcrete(RespectVSkinKind.Combo, "auto", VsrgGameStyle.DjmaxTrilogy).Id == "TrilogyCombo_default",
                        "Trilogy AUTO combo should resolve to TrilogyCombo_default");

                    var triShooting = rv.ResolveFullSetForTheme("TrilogyNote_17");
                    AssertTrue(triShooting.GearId == "TrilogyGear_08" && triShooting.NoteId == "TrilogyNote_17" &&
                        triShooting.CoolbombId == "TrilogyCoolbomb_17" &&
                        triShooting.JudgementId == "TrilogyJudgement_default" &&
                        triShooting.ComboId == "TrilogyCombo_default",
                        "TrilogyNote_17 full set mismatch");

                    var triCat = rv.ResolveFullSetForTheme("TrilogyNote_08");
                    AssertTrue(triCat.GearId == "TrilogyGear_01" && triCat.NoteId == "TrilogyNote_08" &&
                        triCat.CoolbombId == "TrilogyCoolbomb_08",
                        "TrilogyNote_08 full set mismatch");

                    RespectVSkinDescriptor triNoteDesc = rv.ResolveConcrete(RespectVSkinKind.Note, "TrilogyNote_01", VsrgGameStyle.DjmaxTrilogy);
                    var triEvRenderer = new RespectVNoteEventRenderer(triNoteDesc);
                    AssertTrue(triEvRenderer.GetName() == "Trilogy: Basic",
                        $"unexpected Trilogy note theme name: {triEvRenderer.GetName()}");
                    AssertTrue(triNoteDesc.PickerDisplayName == "Trilogy: Basic",
                        $"unexpected Trilogy picker label: {triNoteDesc.PickerDisplayName}");
                    RespectVSkinDescriptor triJudgeDesc = rv.ResolveConcrete(RespectVSkinKind.Judgement, "TrilogyJudgement_default", VsrgGameStyle.DjmaxTrilogy);
                    AssertTrue(triJudgeDesc.PickerDisplayName == "Trilogy: Default",
                        $"Trilogy judgement picker should be 'Trilogy: Default', got {triJudgeDesc.PickerDisplayName}");

                    PlayerData triChart = PreviewModel(ChartFormat.PtffDecrypted, 14);
                    triChart.Tempo = 140f;
                    triChart.HeaderEndTick = 768;
                    uint[] triTracks = { 10, 3, 4, 5, 6, 7, 8, 11 };
                    for (int i = 0; i < triTracks.Length; i++)
                    {
                        AddPreviewNote(triChart, triTracks[i], 48 + i * 6, 0, 6);
                        if (i == 0 || i == 2 || i == 7)
                        {
                            AddPreviewNote(triChart, triTracks[i], 48, 0, 48);
                        }
                    }

                    using (var renderer = new VsrgPlayfieldRenderer())
                    using (var bmp = new Bitmap(600, 720, PixelFormat.Format32bppPArgb))
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        renderer.Skins.SetGear(rv.ResolveConcrete(RespectVSkinKind.Gear, "TrilogyGear_13", VsrgGameStyle.DjmaxTrilogy));
                        renderer.Skins.SetNote(triNoteDesc);
                        renderer.Skins.SetCoolbomb(rv.ResolveConcrete(RespectVSkinKind.Coolbomb, "TrilogyCoolbomb_01", VsrgGameStyle.DjmaxTrilogy));
                        renderer.Skins.SetJudgement(rv.ResolveConcrete(RespectVSkinKind.Judgement, "TrilogyJudgement_default", VsrgGameStyle.DjmaxTrilogy));
                        renderer.Skins.SetCombo(rv.ResolveConcrete(RespectVSkinKind.Combo, "TrilogyCombo_default", VsrgGameStyle.DjmaxTrilogy));

                        AssertTrue(renderer.Skins.Gear != null &&
                            renderer.Skins.Gear.LaneWidth >= 360f && renderer.Skins.Gear.LaneWidth <= 410f,
                            $"Trilogy gear must load with native laneWidth in [360..410], got {renderer.Skins.Gear?.LaneWidth}");
                        AssertTrue(renderer.Skins.Note != null, "Trilogy note skin failed to load");
                        RespectVNoteSpriteEntry s7a, l7a, s7b, l7b, s8a, l8a;
                        AssertTrue(renderer.Skins.Note.TryGetTrackSprites(7, 0, out s7a, out l7a) &&
                            renderer.Skins.Note.TryGetTrackSprites(7, 6, out s7b, out l7b) &&
                            renderer.Skins.Note.TryGetTrackSprites(8, 7, out s8a, out l8a) &&
                            s7a != null && l7a != null && s7b != null && s8a != null,
                            "Trilogy note skin must provide dedicated 7B and 8B sprites including red outer keys");

                        foreach (int keys in new[] { 4, 5, 6, 7, 8 })
                        {
                            renderer.SetProjection(VsrgPlayfieldProjection.Build(triChart, VsrgGameStyle.DjmaxTrilogy, keys));
                            renderer.Paint(new GameplayPreviewRenderContext(g, new RectangleF(0, 0, 600, 720), 52.0, null, false));
                        }
                    }
                    RespectVEditorNoteSkinCache.Clear();
                }
            });

            Test("TrilogyMode_ProfilePreviewAndHorizontalNoteRendering", () =>
            {
                // 7K Trilogy PTFF chart: T10(L), T3..T7, T11(R) — no T8!
                PlayerData tri7 = PreviewModel(ChartFormat.PtffDecrypted, 14);
                tri7.Tempo = 140f;
                for (uint t = 3; t <= 7; t++) AddPreviewNote(tri7, t, 48 + (int)t * 6, 0, 6);
                AddPreviewNote(tri7, 10, 48, 0, 48);
                AddPreviewNote(tri7, 11, 96, 0, 6);

                GameplayPreviewProfileSuggestion triSug = GameplayPreviewProfileResolver.Suggest(tri7);
                AssertTrue(triSug.Profile == GameplayPreviewProfile.Vsrg && !triSug.RequiresConfirmation,
                    $"Trilogy PTFF should suggest Vsrg directly, got {triSug.Profile} (confirm={triSug.RequiresConfirmation})");

                VsrgModeProfile prof7 = VsrgModeResolver.Resolve(tri7);
                AssertTrue(prof7.GameStyle == VsrgGameStyle.DjmaxTrilogy &&
                    prof7.KeyCount == 7 && prof7.VisualColumnCount == 7 && !prof7.HasFxTriggers,
                    $"Trilogy 7K profile mismatch: style={prof7.GameStyle} k={prof7.KeyCount} cols={prof7.VisualColumnCount} fx={prof7.HasFxTriggers}");
                AssertTrue(prof7.Lanes.Count == 7 &&
                    prof7.Lanes[0].SourceTrackIdx == 10 && prof7.Lanes[0].Role == VsrgLaneRole.SideKey && prof7.Lanes[0].ColorSlot == VsrgLaneColorSlot.RedFx &&
                    prof7.Lanes[1].SourceTrackIdx == 3 && prof7.Lanes[1].ColorSlot == VsrgLaneColorSlot.White &&
                    prof7.Lanes[2].SourceTrackIdx == 4 && prof7.Lanes[2].ColorSlot == VsrgLaneColorSlot.Blue &&
                    prof7.Lanes[3].SourceTrackIdx == 5 && prof7.Lanes[3].ColorSlot == VsrgLaneColorSlot.White &&
                    prof7.Lanes[4].SourceTrackIdx == 6 && prof7.Lanes[4].ColorSlot == VsrgLaneColorSlot.Blue &&
                    prof7.Lanes[5].SourceTrackIdx == 7 && prof7.Lanes[5].ColorSlot == VsrgLaneColorSlot.White &&
                    prof7.Lanes[6].SourceTrackIdx == 11 && prof7.Lanes[6].Role == VsrgLaneRole.SideKey && prof7.Lanes[6].ColorSlot == VsrgLaneColorSlot.RedFx,
                    "Trilogy 7K lane order or color slots mismatch");

                // 8K Trilogy PTFF chart: linear 8 columns (not Respect V 6-col overlay FX)
                PlayerData tri8 = PreviewModel(ChartFormat.PtffDecrypted, 14);
                tri8.Tempo = 140f;
                for (uint t = 3; t <= 8; t++) AddPreviewNote(tri8, t, 48, 0, 6);
                AddPreviewNote(tri8, 10, 48, 0, 6);
                AddPreviewNote(tri8, 11, 48, 0, 6);

                VsrgModeProfile prof8 = VsrgModeResolver.Resolve(tri8);
                AssertTrue(prof8.GameStyle == VsrgGameStyle.DjmaxTrilogy &&
                    prof8.KeyCount == 8 && prof8.VisualColumnCount == 8 && !prof8.HasFxTriggers &&
                    prof8.SplitAfterColumn == 4 &&
                    prof8.Lanes[0].SourceTrackIdx == 10 && prof8.Lanes[7].SourceTrackIdx == 11 &&
                    Math.Abs(prof8.Lanes[0].WidthWeight - 1.0) < 0.001,
                    $"Trilogy 8K profile mismatch: k={prof8.KeyCount} cols={prof8.VisualColumnCount} fx={prof8.HasFxTriggers}");

                // Technika PTFF must still route to Technika profile
                PlayerData techPt = PreviewModel(ChartFormat.PtffDecrypted, 8);
                AddPreviewNote(techPt, 0, 48, 0, 6);
                AddPreviewNote(techPt, 1, 72, 0, 6);
                GameplayPreviewProfileSuggestion techSug = GameplayPreviewProfileResolver.Suggest(techPt);
                AssertTrue(techSug.Profile == GameplayPreviewProfile.Technika && techSug.RequiresConfirmation,
                    "Technika PTFF should remain Technika with confirmation");

                // HorizontalTrackRoleMap + TrilogyThemeRenderer render horizontal & palette notes cleanly
                HorizontalTrackRoleMap roleMap = HorizontalTrackRoleMap.Build(tri7);
                AssertTrue(roleMap.IsVsrgChart && roleMap.VsrgProfile != null && roleMap.VsrgProfile.KeyCount == 7,
                    "HorizontalTrackRoleMap should resolve Trilogy 7K VSRG profile");
                AssertTrue(roleMap.GetForTrack(10).Badge == "L" && roleMap.GetForTrack(11).Badge == "R",
                    "HorizontalTrackRoleMap should label T10/T11 as L/R");

                var triRenderer = new TrilogyThemeRenderer { RoleMap = roleMap };
                AssertTrue(triRenderer.GetName() == "Trilogy", "TrilogyThemeRenderer name mismatch");
                AssertTrue(triRenderer.GetTemplates().Count() >= 5, "TrilogyThemeRenderer templates missing");
                using (var bmp = new Bitmap(600, 180, PixelFormat.Format32bppArgb))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Black);
                    var gw = new GraphicsWrapper();
                    gw.UpdateGraphics(g);
                    EventData tap3 = tri7.Tracks.GetTrackAtIndex(3).Events.First();
                    EventData ln10 = tri7.Tracks.GetTrackAtIndex(10).Events.First();
                    triRenderer.RenderNote(gw, tap3, new Rectangle(0, 0, 90, 90), 70, 70);
                    triRenderer.RenderNote(gw, tap3, new Rectangle(140, 15, 120, 120), 200, 75);
                    triRenderer.RenderNote(gw, ln10, new Rectangle(240, 15, 300, 120), 300, 75);
                    gw.UpdateGraphics(null);
                    int litPixels = 0;
                    for (int y = 20; y < 130; y += 2)
                        for (int x = 20; x < 540; x += 4)
                            if (bmp.GetPixel(x, y).R > 20 || bmp.GetPixel(x, y).G > 20 || bmp.GetPixel(x, y).B > 20)
                                litPixels++;
                    AssertTrue(litPixels > 120, $"TrilogyThemeRenderer rendered too few pixels: {litPixels}");
                }
                RespectVEditorNoteSkinCache.Clear();
            });

            Test("EditorNoteSkin_RespectVRendererPaintsVerticalAndHorizontalCanvases", () =>
            {
                string tmp = Path.Combine(Path.GetTempPath(), "djme_ed_noteskin_" + Guid.NewGuid().ToString("N"));
                try
                {
                    BuildSyntheticRespectVSkinPack(tmp);
                    RespectVSkinCatalog cat = RespectVSkinCatalog.Build(tmp);
                    RespectVSkinDescriptor noteDesc = cat.ResolveConcrete(
                        RespectVSkinKind.Note, "NoteDefault", VsrgGameStyle.DjmaxRespectV);
                    AssertTrue(noteDesc.HasAssetDirectory, "synthetic note descriptor missing");

                    var evRenderer = new RespectVNoteEventRenderer(noteDesc);
                    AssertTrue(evRenderer.GetName() == "Respect V: Default",
                        $"unexpected note skin display name: {evRenderer.GetName()}");
                    AssertTrue(evRenderer.GetTemplates().Count() >= 5, "expected note templates");

                    RespectVNoteSkin loaded = evRenderer.GetLoadedSkin();
                    AssertTrue(loaded != null, "RespectVNoteEventRenderer did not load skin");

                    PlayerData chart = CreateSyntheticRespectVChart();
                    chart.Instruments.Add(new InstrumentData { InsNum = 42, Name = "snare.ogg" });
                    foreach (TrackData tr in chart.Tracks)
                    {
                        foreach (EventData ev in tr.Events)
                        {
                            ev.Instrument = chart.Instruments[0];
                        }
                    }

                    // 1. Notes palette preview & Horizontal Timeline rendering path (with pixel continuity assertions)
                    EventData tap = chart.Tracks.GetTrackAtIndex(3).Events.First();
                    EventData ln = chart.Tracks.GetTrackAtIndex(4).Events.Last();
                    var fxLn = new EventData
                    {
                        EventType = EventType.Note,
                        Attribute = (byte)EventAttribute.BasicNote,
                        TrackId = 10,
                        Duration = 48
                    };

                    using (var palBmp = new Bitmap(70, 70, PixelFormat.Format32bppArgb))
                    using (Graphics g = Graphics.FromImage(palBmp))
                    {
                        g.Clear(Color.Transparent);
                        g.ScaleTransform(0.5f, 0.5f);
                        var gw = new GraphicsWrapper();
                        gw.UpdateGraphics(g);
                        evRenderer.RenderEventData(gw, ln, new Rectangle(0, 0, 90, 90), 70, 70);
                        gw.UpdateGraphics(null);
                        Color midPixel = palBmp.GetPixel(35, 35);
                        AssertTrue(midPixel.A > 150,
                            $"palette long note must render a continuous middle body, got alpha={midPixel.A}");
                    }

                    using (var hBmp = new Bitmap(520, 260, PixelFormat.Format32bppArgb))
                    using (Graphics g = Graphics.FromImage(hBmp))
                    {
                        g.Clear(Color.Transparent);
                        var gw = new GraphicsWrapper();
                        gw.UpdateGraphics(g);
                        evRenderer.RenderEventData(gw, tap, new Rectangle(20, 10, 48, 120), 44, 60);
                        evRenderer.RenderEventData(gw, ln, new Rectangle(80, 10, 120 + ln.VirtualDuration, 120), 100, 60);
                        evRenderer.RenderEventData(gw, fxLn, new Rectangle(80, 130, 120 + fxLn.VirtualDuration, 120), 100, 190);
                        gw.UpdateGraphics(null);

                        Color keyMid = hBmp.GetPixel(100 + ln.VirtualDuration / 2, 60);
                        Color fxMid = hBmp.GetPixel(100 + fxLn.VirtualDuration / 2, 190);
                        AssertTrue(keyMid.A > 150,
                            $"horizontal timeline key long note body missing at midpoint (alpha={keyMid.A})");
                        AssertTrue(fxMid.A > 150,
                            $"horizontal timeline FX long note body missing at midpoint (alpha={fxMid.A})");
                    }

                    // 2. Vertical VSRG Editor canvas rendering path (with official skin & null fallback)
                    var doc = new EditorDocumentContext(chart, "synthetic_8b.bytes", new UndoManager());
                    var allEvents = chart.Tracks.SelectMany(t => t.Events).ToList();
                    doc.Selection.Replace(new[] { allEvents[0] });

                    using (var vRenderer = new VerticalChartRenderer())
                    using (var vBmp = new Bitmap(680, 540, PixelFormat.Format32bppPArgb))
                    using (Graphics g = Graphics.FromImage(vBmp))
                    {
                        var layout = new VerticalEditorLayout();
                        var overlay = new VerticalRenderOverlayState
                        {
                            HoveredEvent = allEvents.Count > 1 ? allEvents[1] : null,
                            PlayheadVirtualTick = 48 * EventData.VirtualTickSize,
                            QuantizeDivision = 8
                        };

                        vRenderer.NoteSkin = loaded;
                        foreach (int keys in new[] { 4, 5, 6, 8 })
                        {
                            VsrgModeProfile prof = VsrgModeResolver.Resolve(chart, VsrgGameStyle.DjmaxRespectV, keys);
                            layout.Update(new Rectangle(0, 0, 680, 540), prof, Array.Empty<VerticalAuxColumn>());
                            vRenderer.Render(g, layout, doc, allEvents, overlay);
                        }

                        vRenderer.NoteSkin = null;
                        vRenderer.Render(g, layout, doc, allEvents, overlay);
                    }
                }
                finally
                {
                    RespectVEditorNoteSkinCache.Clear();
                    TryDeleteDirectory(tmp);
                }
            });

            Test("DocumentCapabilities_DistinguishesAllChartGamesAndModes", () =>
            {
                // 1. DJMAX RESPECT V 8B +SIDE (.bytes)
                PlayerData rv8b = CreateSyntheticRespectVChart();
                DocumentCapabilities rv8bCap = DocumentCapabilities.Resolve(rv8b);
                AssertTrue(rv8bCap.GameDisplayName == "DJMAX RESPECT V 8B +SIDE",
                    $"unexpected Respect V 8B game name: {rv8bCap.GameDisplayName}");
                AssertTrue(rv8bCap.StatusLabel == "RESPECT V 8B - EDITABLE",
                    $"unexpected Respect V 8B status label: {rv8bCap.StatusLabel}");
                AssertTrue(rv8bCap.IsRespectV, "Respect V 8B must set IsRespectV=true");

                // 2. DJMAX RESPECT V 4B (.bytes, no side)
                PlayerData rv4b = PreviewModel(ChartFormat.TrailerRespectV, 8);
                for (uint t = 3; t <= 6; t++) AddPreviewNote(rv4b, t, 48, 0, 6);
                DocumentCapabilities rv4bCap = DocumentCapabilities.Resolve(rv4b);
                AssertTrue(rv4bCap.GameDisplayName == "DJMAX RESPECT V 4B",
                    $"unexpected Respect V 4B game name: {rv4bCap.GameDisplayName}");
                AssertTrue(rv4bCap.StatusLabel == "RESPECT V 4B - EDITABLE",
                    $"unexpected Respect V 4B status label: {rv4bCap.StatusLabel}");

                // 3. DJMAX TECHNIKA Q 2-Line (.bytes with Track 0..1 notes + classic track names)
                PlayerData tq2 = PreviewModel(ChartFormat.TrailerRespectV, 12);
                tq2.Tracks.GetTrackAtIndex(0).TrackName = "Dummy";
                tq2.Tracks.GetTrackAtIndex(1).TrackName = "(1P)Line 1";
                AddPreviewNote(tq2, 0, 48, (byte)EventAttribute.PressNote, 24);
                AddPreviewNote(tq2, 1, 96, 0, 6);
                DocumentCapabilities tq2Cap = DocumentCapabilities.Resolve(tq2);
                AssertTrue(tq2Cap.GameDisplayName == "DJMAX TECHNIKA Q (2-LINE)",
                    $"unexpected Technika Q game name: {tq2Cap.GameDisplayName}");
                AssertTrue(tq2Cap.StatusLabel == "TECHNIKA Q - EDITABLE",
                    $"unexpected Technika Q status label: {tq2Cap.StatusLabel}");

                // 4. DJMAX TECHNIKA Arcade 4-Line (encrypted .pt)
                PlayerData dmt4 = PreviewModel(ChartFormat.PtffEncryptedTechnika, 16);
                dmt4.Encrypted = true;
                for (uint t = 0; t <= 3; t++) AddPreviewNote(dmt4, t, 48 + (int)t * 12, 0, 6);
                DocumentCapabilities dmt4Cap = DocumentCapabilities.Resolve(dmt4);
                AssertTrue(dmt4Cap.GameDisplayName == "DJMAX TECHNIKA (4-LINE)",
                    $"unexpected Technika Arcade game name: {dmt4Cap.GameDisplayName}");
                AssertTrue(dmt4Cap.StatusLabel == "EDITABLE",
                    $"unexpected Technika Arcade status label: {dmt4Cap.StatusLabel}");

                // 5. DJMAX TRILOGY 6K & 7K (.pt)
                PlayerData tri6 = PreviewModel(ChartFormat.PtffDecrypted, 12);
                for (uint t = 3; t <= 8; t++) AddPreviewNote(tri6, t, 48, 0, 6);
                DocumentCapabilities tri6Cap = DocumentCapabilities.Resolve(tri6);
                AssertTrue(tri6Cap.GameDisplayName == "DJMAX TRILOGY 6K",
                    $"unexpected Trilogy 6K game name: {tri6Cap.GameDisplayName}");
                AssertTrue(ZonesRenderer.ResolveAutoZoneName(tri6) == "Trilogy 6 keys",
                    $"unexpected Trilogy 6K lane guide: {ZonesRenderer.ResolveAutoZoneName(tri6)}");

                PlayerData tri7 = PreviewModel(ChartFormat.PtffDecrypted, 12);
                for (uint t = 3; t <= 7; t++) AddPreviewNote(tri7, t, 48, 0, 6);
                AddPreviewNote(tri7, 10, 96, 0, 6);
                DocumentCapabilities tri7Cap = DocumentCapabilities.Resolve(tri7);
                AssertTrue(tri7Cap.GameDisplayName == "DJMAX TRILOGY 7K",
                    $"unexpected Trilogy 7K game name: {tri7Cap.GameDisplayName}");
                AssertTrue(ZonesRenderer.ResolveAutoZoneName(tri7) == "Trilogy 7 keys",
                    $"unexpected Trilogy 7K lane guide: {ZonesRenderer.ResolveAutoZoneName(tri7)}");

                // 6. TECHMANIA (.tech with 3 playable lanes)
                PlayerData tech3 = PreviewModel(ChartFormat.TechmaniaTrack, 4);
                tech3.TechMetadata = new DJMaxEditor.Files.Tech.TechMetadata { PlayableLanes = 3 };
                DocumentCapabilities tech3Cap = DocumentCapabilities.Resolve(tech3);
                AssertTrue(tech3Cap.GameDisplayName == "TECHMANIA (3-LINE)",
                    $"unexpected Techmania game name: {tech3Cap.GameDisplayName}");

                // 7. DJMAX CYCLON (.xml)
                PlayerData cyclon = PreviewModel(ChartFormat.CyclonXml, 4);
                DocumentCapabilities cyclonCap = DocumentCapabilities.Resolve(cyclon);
                AssertTrue(cyclonCap.GameDisplayName == "DJMAX CYCLON",
                    $"unexpected Cyclon game name: {cyclonCap.GameDisplayName}");

                // 8. BMS 8K (.bms)
                PlayerData bms = PreviewModel(ChartFormat.BmsClassic, 9);
                bms.BmsMetadata = new DJMaxEditor.Files.bms.BmsMetadata();
                string[] bmsChannels = { "16", "11", "12", "13", "14", "15", "18", "19" };
                for (int i = 0; i < bmsChannels.Length; i++)
                {
                    bms.BmsMetadata.TrackChannels[(uint)i] = bmsChannels[i];
                }
                DocumentCapabilities bmsCap = DocumentCapabilities.Resolve(bms);
                AssertTrue(bmsCap.GameDisplayName == "BMS / VSRG 8K",
                    $"unexpected BMS game name: {bmsCap.GameDisplayName}");
            });
        }

        private static PlayerData CreateSyntheticRespectVChart()
        {
            PlayerData pd = PreviewModel(ChartFormat.TrailerRespectV, 13);
            pd.Tempo = 140f;
            pd.HeaderEndTick = 768;
            // Populate 6B/8B playable tracks (3..8) + FX (10,11) + Side (2,9)
            uint[] playable = { 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };
            for (int i = 0; i < playable.Length; i++)
            {
                AddPreviewNote(pd, playable[i], 48 + i * 6, 0, 6);
                if (i == 1)
                {
                    AddPreviewNote(pd, playable[i], 48, 0, 48);
                }
            }
            return pd;
        }

        private static void BuildSyntheticRespectVSkinPack(string localAssetsRoot)
        {
            string rv = Path.Combine(localAssetsRoot, "RespectV");
            string gearDir = Path.Combine(rv, "Gears", "GearGlory");
            string noteDir = Path.Combine(rv, "Notes", "NoteDefault");
            string commonNoteDir = Path.Combine(rv, "Notes", "_common");
            string cbDir = Path.Combine(rv, "Coolbombs", "CoolbombDefault");
            string jDir = Path.Combine(rv, "Judgements", "JudgementDefault");
            string cDir = Path.Combine(rv, "Combos", "ComboDefault");

            Directory.CreateDirectory(gearDir);
            Directory.CreateDirectory(noteDir);
            Directory.CreateDirectory(commonNoteDir);
            Directory.CreateDirectory(cbDir);
            Directory.CreateDirectory(jDir);
            Directory.CreateDirectory(cDir);

            File.WriteAllText(Path.Combine(rv, "catalog.json"),
                "{\"gears\":[{\"id\":\"GearGlory\",\"displayName\":\"Glory Day\",\"accentColor\":\"#FB19A3\"}]," +
                "\"notes\":[{\"id\":\"NoteDefault\",\"displayName\":\"RESPECT Default\"}]," +
                "\"coolbombs\":[{\"id\":\"CoolbombDefault\",\"displayName\":\"RESPECT Default\"}]," +
                "\"judgements\":[{\"id\":\"JudgementDefault\",\"displayName\":\"RESPECT Default\"}]," +
                "\"combos\":[{\"id\":\"ComboDefault\",\"displayName\":\"RESPECT Default\"}]}");

            // Gear (stretch-height BG strip + flipped right pillar + 4B/6B button hit overlays)
            WriteSolidPng(Path.Combine(gearDir, "bg.png"), 502, 16, Color.FromArgb(230, 12, 16, 28));
            WriteSolidPng(Path.Combine(gearDir, "jl.png"), 502, 24, Color.DeepSkyBlue);
            WriteSolidPng(Path.Combine(gearDir, "side.png"), 32, 1080, Color.SteelBlue);
            WriteSolidPng(Path.Combine(gearDir, "btn.png"), 120, 120, Color.DimGray);
            WriteSolidPng(Path.Combine(gearDir, "btn_hit.png"), 120, 120, Color.Cyan);
            WriteSolidPng(Path.Combine(gearDir, "beam.png"), 80, 600, Color.FromArgb(140, 80, 210, 255));
            File.WriteAllText(Path.Combine(gearDir, "manifest.json"),
                "{\"judgmentY\":-246.0,\"accentColor\":\"#36D5FF\"," +
                "\"bg\":{\"name\":\"BG\",\"file\":\"bg.png\",\"x\":0,\"y\":0,\"w\":502,\"h\":16,\"pivotX\":0.5,\"pivotY\":0.5,\"order\":1}," +
                "\"judgmentLine\":{\"name\":\"JudgmentLine\",\"file\":\"jl.png\",\"x\":0,\"y\":-246,\"w\":502,\"h\":24,\"pivotX\":0.5,\"pivotY\":0.5,\"order\":13}," +
                "\"frameLayers\":[{\"name\":\"L\",\"file\":\"side.png\",\"x\":-265,\"y\":0,\"scaleX\":1,\"scaleY\":1,\"w\":32,\"h\":1080,\"pivotX\":0.5,\"pivotY\":0.5,\"order\":300}," +
                "{\"name\":\"R\",\"file\":\"side.png\",\"x\":265,\"y\":0,\"scaleX\":-1,\"scaleY\":1,\"w\":32,\"h\":1080,\"pivotX\":0.5,\"pivotY\":0.5,\"order\":300}]," +
                "\"modes\":{\"4B\":{\"buttons\":{\"1\":{\"normal\":{\"name\":\"Btn1\",\"file\":\"btn.png\",\"x\":-180,\"y\":-340,\"w\":120,\"h\":120,\"order\":312}," +
                "\"keypressbar\":{\"name\":\"K1\",\"file\":\"beam.png\",\"x\":-180,\"y\":-330,\"w\":120,\"h\":600,\"pivotX\":0.5,\"pivotY\":0.0,\"order\":199}," +
                "\"decos\":[]}},\"extras\":[{\"name\":\"Btn_Hit\",\"file\":\"btn_hit.png\",\"x\":-180,\"y\":-340,\"w\":120,\"h\":120,\"order\":313}]}}}");

            // Notes
            WriteSolidPng(Path.Combine(noteDir, "n.png"), 80, 28, Color.White);
            WriteSolidPng(Path.Combine(noteDir, "ln.png"), 80, 40, Color.DeepSkyBlue);
            WriteSolidPng(Path.Combine(commonNoteDir, "note_L1_r.png"), 240, 28, Color.Crimson);
            WriteSolidPng(Path.Combine(commonNoteDir, "note_R1_r.png"), 240, 28, Color.Crimson);
            WriteSolidPng(Path.Combine(commonNoteDir, "note_L1_b.png"), 240, 28, Color.Cyan);
            WriteSolidPng(Path.Combine(commonNoteDir, "note_R1_y.png"), 240, 28, Color.Orange);
            string trackJson = "{\"single\":{\"file\":\"n.png\",\"w\":80,\"h\":28},\"long\":{\"file\":\"ln.png\",\"w\":80,\"h\":40,\"border\":[0,8,0,8]}}";
            File.WriteAllText(Path.Combine(noteDir, "manifest.json"),
                "{\"id\":\"NoteDefault\",\"displayName\":\"RESPECT Default\",\"modes\":{" +
                "\"4B\":{\"Track1\":" + trackJson + ",\"Track2\":" + trackJson + ",\"Track3\":" + trackJson + ",\"Track4\":" + trackJson + "}," +
                "\"5B\":{\"Track1\":" + trackJson + ",\"Track2\":" + trackJson + ",\"Track3\":" + trackJson + ",\"Track4\":" + trackJson + ",\"Track5\":" + trackJson + "}," +
                "\"6B\":{\"Track1\":" + trackJson + ",\"Track2\":" + trackJson + ",\"Track3\":" + trackJson + ",\"Track4\":" + trackJson + ",\"Track5\":" + trackJson + ",\"Track6\":" + trackJson + "}}}");

            // Coolbomb
            WriteSolidPng(Path.Combine(cbDir, "max_0000.png"), 128, 128, Color.FromArgb(180, 255, 220, 100));
            WriteSolidPng(Path.Combine(cbDir, "max_0001.png"), 128, 128, Color.FromArgb(140, 120, 220, 255));
            File.WriteAllText(Path.Combine(cbDir, "manifest.json"),
                "{\"id\":\"CoolbombDefault\",\"fps\":60.0,\"maxFrames\":[\"max_0000.png\",\"max_0001.png\"],\"normalFrames\":[]}");

            // Judgement
            WriteSolidPng(Path.Combine(jDir, "max.png"), 160, 48, Color.Gold);
            File.WriteAllText(Path.Combine(jDir, "manifest.json"),
                "{\"id\":\"JudgementDefault\",\"sprites\":{\"MAX\":\"max.png\"}}");

            // Combo
            WriteSolidPng(Path.Combine(cDir, "combo_label.png"), 96, 24, Color.White);
            var digMap = new List<string>();
            for (int d = 0; d < 10; d++)
            {
                WriteSolidPng(Path.Combine(cDir, d + ".png"), 32, 48, Color.White);
                digMap.Add("\"" + d + "\":\"" + d + ".png\"");
            }
            File.WriteAllText(Path.Combine(cDir, "manifest.json"),
                "{\"id\":\"ComboDefault\",\"label\":\"combo_label.png\",\"digits\":{" + string.Join(",", digMap) + "}}");
        }

        private static void WriteSolidPng(string path, int w, int h, Color color)
        {
            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(color);
                bmp.Save(path, ImageFormat.Png);
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
