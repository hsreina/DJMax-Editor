using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using DJMaxEditor.DJMax;
using DJMaxEditor.Editor;
using DJMaxEditor.Files.FormatDetection;
using DJMaxEditor.Modes;
using DJMaxEditor.UI;

namespace DJMaxEditor.Preview
{
    /// <summary>
    /// Dockable, read-only visualization of the active document.
    /// Compact 2-row core controls sit above collapsible SKINS and EFFECTORS drawers
    /// (both collapsed by default) so the gameplay playfield claims maximum vertical height.
    /// </summary>
    public sealed class GameplayPreviewForm : ToolWindow
    {
        private readonly Panel _header;
        private readonly Label _titleLabel;
        private readonly Label _status;
        private readonly FlowLayoutPanel _coreRow;
        private readonly FlowLayoutPanel _drawerToggleRow;
        private readonly Button _skinsToggleButton;
        private readonly Button _effectorsToggleButton;
        private readonly FlowLayoutPanel _skinsDrawer;
        private readonly FlowLayoutPanel _effectorsDrawer;

        private readonly GameplayPreviewControl _preview;
        private readonly StudioDropdown _scroll;
        private readonly StudioDropdown _fader;
        private readonly StudioDropdown _line;
        private readonly StudioDropdown _speed;
        private readonly StudioDropdown _spriteSet;
        private readonly Button _browseSpriteRoot;
        private readonly StudioDropdown _technikaTheme;
        private readonly StudioDropdown _bgaToggle;
        private readonly Button _bgaLoadButton;
        private readonly StudioDropdown _modeSelector;
        private readonly StudioDropdown _vsrgKeyMode;
        private readonly StudioDropdown _vsrgHiSpeed;
        private readonly StudioDropdown _vsrgScrollMode;
        private readonly StudioDropdown _vsrgLaneCover;
        private readonly StudioDropdown _vsrgMirror;
        private readonly StudioDropdown _vsrgGearSkin;
        private readonly StudioDropdown _vsrgNoteSkin;
        private readonly StudioDropdown _vsrgCoolbombSkin;
        private readonly StudioDropdown _vsrgJudgementSkin;
        private readonly StudioDropdown _vsrgComboSkin;
        private readonly StudioDropdown _cyclonSpeed;
        private readonly StudioDropdown _cyclonStageTheme;
        private readonly StudioDropdown _cyclonNoteEffector;
        private readonly StudioDropdown _cyclonMirror;

        private readonly Control _modeUnit;
        private readonly Control _spriteSetUnit;
        private readonly Control _technikaThemeUnit;
        private readonly Control _scrollUnit;
        private readonly Control _faderUnit;
        private readonly Control _lineUnit;
        private readonly Control _speedUnit;
        private readonly Control _vsrgKeyModeUnit;
        private readonly Control _vsrgHiSpeedUnit;
        private readonly Control _vsrgScrollModeUnit;
        private readonly Control _vsrgLaneCoverUnit;
        private readonly Control _vsrgMirrorUnit;
        private readonly Control _vsrgGearUnit;
        private readonly Control _vsrgNoteUnit;
        private readonly Control _vsrgCoolbombUnit;
        private readonly Control _vsrgJudgementUnit;
        private readonly Control _vsrgComboUnit;
        private readonly Control _cyclonSpeedUnit;
        private readonly Control _cyclonStageThemeUnit;
        private readonly Control _cyclonNoteEffectorUnit;
        private readonly Control _cyclonMirrorUnit;
        private readonly Control _bgaUnit;

        private readonly Label _modeCaption;
        private readonly Label _spriteSetCaption;
        private readonly Label _technikaThemeCaption;
        private readonly Label _scrollCaption;
        private readonly Label _faderCaption;
        private readonly Label _lineCaption;
        private readonly Label _speedCaption;
        private readonly Label _vsrgKeyModeCaption;
        private readonly Label _vsrgHiSpeedCaption;
        private readonly Label _vsrgScrollModeCaption;
        private readonly Label _vsrgLaneCoverCaption;
        private readonly Label _vsrgMirrorCaption;
        private readonly Label _vsrgGearCaption;
        private readonly Label _vsrgNoteCaption;
        private readonly Label _vsrgCoolbombCaption;
        private readonly Label _vsrgJudgementCaption;
        private readonly Label _vsrgComboCaption;
        private readonly Label _cyclonSpeedCaption;
        private readonly Label _cyclonStageThemeCaption;
        private readonly Label _cyclonNoteEffectorCaption;
        private readonly Label _cyclonMirrorCaption;
        private readonly Label _bgaCaption;

        private readonly ToolTip _importTips;
        private readonly List<Button> _importButtons = new List<Button>();
        private Image _sharedImportIcon;
        private bool _skinsExpanded;
        private bool _effectorsExpanded;
        private bool _updatingBga;
        private bool _updatingModeUi;
        private bool _updatingSkinUi;
        private List<TechnikaStageThemeDescriptor> _technikaThemes;
        private RespectVSkinCatalog _respectVSkinCatalog;
        private int _manualSpeedIndex = 1;
        private bool _updatingSpeed;
        private List<TechnikaSpriteStyle> _spriteStyles;
        private bool _updatingSpriteSet;
        private int _spriteStyleLoadGeneration;
        private const double StatusUpdateIntervalMilliseconds = 65.0;
        private readonly Stopwatch _playbackClock = Stopwatch.StartNew();
        private double _playbackFrameIntervalMilliseconds;
        private double _lastPlaybackFrameMilliseconds = -1000.0;
        private double _lastStatusUpdateMilliseconds = -1000.0;

        public GameplayPreviewForm()
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = StudioDesignSystem.Void;
            ClientSize = new Size(720, 520);
            MinimumSize = new Size(340, 260);
            ShowHint = WeifenLuo.WinFormsUI.Docking.DockState.DockRight;
            TabText = StudioLocale.T("Gameplay Preview", "实时预览");
            Text = TabText;

            _header = new Panel
            {
                BackColor = StudioDesignSystem.Deck,
                Dock = DockStyle.Top,
                Height = 120,
                Padding = new Padding(10, 6, 10, 6)
            };
            _header.Paint += delegate (object s, PaintEventArgs e)
            {
                using (var pen = new Pen(StudioDesignSystem.Border))
                {
                    e.Graphics.DrawLine(pen, 0, _header.Height - 1, _header.Width, _header.Height - 1);
                }
            };

            _titleLabel = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Top,
                Font = StudioDesignSystem.DisplayFont(9.5f),
                ForeColor = StudioDesignSystem.Frost,
                Padding = new Padding(0, 0, 0, 1)
            };
            _status = new Label
            {
                AutoEllipsis = true,
                Dock = DockStyle.Top,
                Font = StudioDesignSystem.BodyFont(8f),
                ForeColor = StudioDesignSystem.Muted,
                Height = 18,
                Text = "NO DOCUMENT"
            };

            _scroll = BuildEffectorCombo(new object[]
            {
                "OFF", "Reverse", "Left ALL", "Right ALL"
            });
            _scroll.SelectedIndexChanged += delegate
            {
                if (_scroll.SelectedIndex >= 0)
                {
                    _preview.ScrollDirection = (TechnikaScrollDirection)_scroll.SelectedIndex;
                }
            };

            _fader = BuildEffectorCombo(new object[]
            {
                "OFF", "FADE IN", "FADE IN 2", "FADE OUT", "FADE OUT 2"
            });
            _fader.SelectedIndexChanged += delegate
            {
                if (_fader.SelectedIndex >= 0)
                {
                    _preview.NoteFader = (TechnikaNoteFader)_fader.SelectedIndex;
                }
            };

            _line = BuildEffectorCombo(new object[]
            {
                "ON", "BLINK", "BLINK2", "BLIND"
            });
            _line.SelectedIndexChanged += delegate
            {
                if (_line.SelectedIndex >= 0)
                {
                    _preview.LineEffector = (TechnikaLineEffector)_line.SelectedIndex;
                }
            };

            _speed = BuildEffectorCombo(new object[]
            {
                "1/2", "1 (DEFAULT)", "2"
            });
            _speed.SelectedIndexChanged += delegate
            {
                if (_updatingSpeed || _speed.SelectedIndex < 0)
                {
                    return;
                }
                _manualSpeedIndex = _speed.SelectedIndex;
                _preview.ScrollSpeed = SpeedAtIndex(_speed.SelectedIndex);
            };

            _spriteStyles = new List<TechnikaSpriteStyle>(TechnikaSpriteCatalog.Build());
            var spriteSetNames = new object[_spriteStyles.Count];
            for (int i = 0; i < _spriteStyles.Count; i++)
            {
                spriteSetNames[i] = _spriteStyles[i].DisplayName;
            }
            _spriteSet = BuildEffectorCombo(spriteSetNames);
            _spriteSet.SelectedIndexChanged += delegate
            {
                if (_updatingSpriteSet || _spriteSet.SelectedIndex < 0)
                {
                    return;
                }
                ApplySpriteStyle(_spriteStyles[_spriteSet.SelectedIndex], notifyListeners: true);
            };
            _browseSpriteRoot = CreateImportButton();
            _browseSpriteRoot.Click += delegate { BrowseSpriteRoot(); };

            _technikaThemes = new List<TechnikaStageThemeDescriptor>(TechnikaStageThemeCatalog.Build());
            var stageThemeNames = new object[_technikaThemes.Count];
            for (int i = 0; i < _technikaThemes.Count; i++)
            {
                stageThemeNames[i] = _technikaThemes[i].DisplayName;
            }
            _technikaTheme = BuildEffectorCombo(stageThemeNames);
            _technikaTheme.SelectedIndexChanged += delegate
            {
                if (_updatingSkinUi || _technikaTheme.SelectedIndex < 0) return;
                TechnikaStageThemeDescriptor picked = _technikaThemes[_technikaTheme.SelectedIndex];
                FeatureFlags.SetPreviewTechnikaThemeId(picked.Id);
                _preview.ApplyTechnikaStageTheme(picked);
                UpdateDrawerToggleLabels();
                UpdateStatus();
            };

            _preview = new GameplayPreviewControl();
            _preview.BgaChanged += delegate { SyncBgaToggleUi(); UpdateStatus(); };
            _preview.VsrgSettingsChanged += delegate { SyncVsrgControlsFromPreview(); UpdateStatus(); };
            _preview.CyclonSettingsChanged += delegate { SyncCyclonControlsFromPreview(); UpdateStatus(); };

            _modeSelector = BuildEffectorCombo(new object[]
            {
                "AUTO", "TECHNIKA", "CYCLON", "RESPECT V", "TRILOGY", "EZ2ON"
            });
            _modeSelector.SelectedIndexChanged += delegate
            {
                if (_updatingModeUi || _modeSelector.SelectedIndex < 0) return;
                ApplyModeSelection(_modeSelector.SelectedIndex);
            };

            _vsrgKeyMode = BuildEffectorCombo(new object[]
            {
                "AUTO", "4B / 4K", "5B / 5K", "6B / 6K", "7K", "8B / 8K"
            });
            _vsrgKeyMode.SelectedIndexChanged += delegate
            {
                if (_updatingModeUi || _vsrgKeyMode.SelectedIndex < 0) return;
                switch (_vsrgKeyMode.SelectedIndex)
                {
                    case 1: _preview.VsrgKeyCountOverride = 4; break;
                    case 2: _preview.VsrgKeyCountOverride = 5; break;
                    case 3: _preview.VsrgKeyCountOverride = 6; break;
                    case 4: _preview.VsrgKeyCountOverride = 7; break;
                    case 5: _preview.VsrgKeyCountOverride = 8; break;
                    default: _preview.VsrgKeyCountOverride = null; break;
                }
            };

            _vsrgHiSpeed = BuildEffectorCombo(new object[]
            {
                "1.0x", "1.5x", "2.0x", "2.5x", "3.0x", "3.5x", "4.0x",
                "4.5x", "5.0x", "5.5x", "6.0x", "7.0x", "8.0x", "9.0x"
            });
            _vsrgHiSpeed.SelectedIndex = 5; // 3.5x default
            _vsrgHiSpeed.SelectedIndexChanged += delegate
            {
                if (_updatingModeUi || _vsrgHiSpeed.SelectedIndex < 0) return;
                _preview.VsrgHiSpeed = VsrgSpeedAtIndex(_vsrgHiSpeed.SelectedIndex);
            };

            _vsrgScrollMode = BuildEffectorCombo(new object[] { "X-MOD (BPM)", "C-MOD" });
            _vsrgScrollMode.SelectedIndexChanged += delegate
            {
                if (_updatingModeUi || _vsrgScrollMode.SelectedIndex < 0) return;
                _preview.VsrgScrollMode = _vsrgScrollMode.SelectedIndex == 1
                    ? VsrgScrollMode.CModConstant
                    : VsrgScrollMode.XModBpm;
            };

            _vsrgLaneCover = BuildEffectorCombo(new object[]
            {
                "OFF", "SUDDEN 20%", "SUDDEN 35%", "HIDDEN 25%"
            });
            _vsrgLaneCover.SelectedIndexChanged += delegate
            {
                if (_updatingModeUi || _vsrgLaneCover.SelectedIndex < 0) return;
                _preview.VsrgLaneCover = (VsrgLaneCoverMode)_vsrgLaneCover.SelectedIndex;
                UpdateDrawerToggleLabels();
            };

            _vsrgMirror = BuildEffectorCombo(new object[] { "OFF", "ON" });
            _vsrgMirror.SelectedIndexChanged += delegate
            {
                if (_updatingModeUi || _vsrgMirror.SelectedIndex < 0) return;
                _preview.VsrgMirror = _vsrgMirror.SelectedIndex == 1;
                UpdateDrawerToggleLabels();
            };

            _respectVSkinCatalog = _preview.RespectVSkinCatalog;
            _vsrgGearSkin = BuildSkinCombo(_respectVSkinCatalog.Gears, RespectVSkinKind.Gear, FeatureFlags.SetPreviewVsrgGearSkinId);
            _vsrgNoteSkin = BuildSkinCombo(_respectVSkinCatalog.Notes, RespectVSkinKind.Note, FeatureFlags.SetPreviewVsrgNoteSkinId);
            _vsrgCoolbombSkin = BuildSkinCombo(_respectVSkinCatalog.Coolbombs, RespectVSkinKind.Coolbomb, FeatureFlags.SetPreviewVsrgCoolbombSkinId);
            _vsrgJudgementSkin = BuildSkinCombo(_respectVSkinCatalog.Judgements, RespectVSkinKind.Judgement, FeatureFlags.SetPreviewVsrgJudgementSkinId);
            _vsrgComboSkin = BuildSkinCombo(_respectVSkinCatalog.Combos, RespectVSkinKind.Combo, FeatureFlags.SetPreviewVsrgComboSkinId);

            var cyclonSpeedLabels = new object[CyclonPlayfieldProjection.SpeedPresets.Length];
            for (int i = 0; i < CyclonPlayfieldProjection.SpeedPresets.Length; i++)
            {
                cyclonSpeedLabels[i] = CyclonPlayfieldProjection.SpeedPresets[i].Label;
            }
            _cyclonSpeed = BuildEffectorCombo(cyclonSpeedLabels);
            _cyclonSpeed.SelectedIndex = CyclonPlayfieldProjection.DefaultSpeedIndex;
            _cyclonSpeed.SelectedIndexChanged += delegate
            {
                if (_updatingModeUi || _cyclonSpeed.SelectedIndex < 0) return;
                _preview.CyclonSpeedIndex = _cyclonSpeed.SelectedIndex;
            };

            _cyclonStageTheme = BuildEffectorCombo(new object[]
            {
                "Auto (Fever)", "Classic (Blue)", "Fever (Gold)", "Extreme (Red)"
            });
            _cyclonStageTheme.SelectedIndexChanged += delegate
            {
                if (_updatingModeUi || _cyclonStageTheme.SelectedIndex < 0) return;
                _preview.CyclonStageTheme = (CyclonStageTheme)_cyclonStageTheme.SelectedIndex;
                UpdateDrawerToggleLabels();
            };

            _cyclonNoteEffector = BuildEffectorCombo(new object[]
            {
                "OFF", "FADE IN", "FADE OUT", "BLINK"
            });
            _cyclonNoteEffector.SelectedIndexChanged += delegate
            {
                if (_updatingModeUi || _cyclonNoteEffector.SelectedIndex < 0) return;
                _preview.CyclonNoteEffector = (CyclonNoteEffector)_cyclonNoteEffector.SelectedIndex;
                UpdateDrawerToggleLabels();
            };

            _cyclonMirror = BuildEffectorCombo(new object[] { "OFF", "ON" });
            _cyclonMirror.SelectedIndexChanged += delegate
            {
                if (_updatingModeUi || _cyclonMirror.SelectedIndex < 0) return;
                _preview.CyclonMirror = _cyclonMirror.SelectedIndex == 1;
                UpdateDrawerToggleLabels();
            };

            _bgaToggle = BuildEffectorCombo(new object[] { "ON", "OFF" });
            _bgaToggle.SelectedIndexChanged += delegate
            {
                if (_updatingBga || _bgaToggle.SelectedIndex < 0)
                {
                    return;
                }
                _preview.BgaEnabled = _bgaToggle.SelectedIndex == 0;
                UpdateStatus();
            };
            _bgaLoadButton = CreateImportButton();
            _bgaLoadButton.Click += delegate { BrowseBga(); };

            _importTips = new ToolTip();

            _modeUnit = BuildEffectorUnit("MODE", _modeSelector, out _modeCaption, 98);
            _vsrgKeyModeUnit = BuildEffectorUnit("KEYS", _vsrgKeyMode, out _vsrgKeyModeCaption, 82);
            _vsrgHiSpeedUnit = BuildEffectorUnit("HI-SPEED", _vsrgHiSpeed, out _vsrgHiSpeedCaption, 72);
            _vsrgScrollModeUnit = BuildEffectorUnit("SCROLL", _vsrgScrollMode, out _vsrgScrollModeCaption, 108);
            _speedUnit = BuildEffectorUnit("SPEED", _speed, out _speedCaption, 104);
            _cyclonSpeedUnit = BuildEffectorUnit("SPEED", _cyclonSpeed, out _cyclonSpeedCaption, 78);
            _bgaUnit = BuildEffectorUnit("BGA", _bgaToggle, out _bgaCaption, 66, 26, 34, _bgaLoadButton);

            // Skins drawer units
            _spriteSetUnit = BuildEffectorUnit("SPRITE SET", _spriteSet, out _spriteSetCaption, 148, 26, 34, _browseSpriteRoot);
            _technikaThemeUnit = BuildEffectorUnit("STAGE THEME", _technikaTheme, out _technikaThemeCaption, 138);
            _cyclonStageThemeUnit = BuildEffectorUnit("STAGE RING", _cyclonStageTheme, out _cyclonStageThemeCaption, 132);
            _vsrgGearUnit = BuildEffectorUnit("GEAR SKIN", _vsrgGearSkin, out _vsrgGearCaption, 122);
            _vsrgNoteUnit = BuildEffectorUnit("NOTE SKIN", _vsrgNoteSkin, out _vsrgNoteCaption, 118);
            _vsrgCoolbombUnit = BuildEffectorUnit("COOLBOMB", _vsrgCoolbombSkin, out _vsrgCoolbombCaption, 116);
            _vsrgJudgementUnit = BuildEffectorUnit("JUDGEMENT", _vsrgJudgementSkin, out _vsrgJudgementCaption, 116);
            _vsrgComboUnit = BuildEffectorUnit("COMBO", _vsrgComboSkin, out _vsrgComboCaption, 112);

            // Effectors drawer units
            _scrollUnit = BuildEffectorUnit("TIMELINE", _scroll, out _scrollCaption, 106);
            _faderUnit = BuildEffectorUnit("NOTE FADER", _fader, out _faderCaption, 106);
            _lineUnit = BuildEffectorUnit("LINE", _line, out _lineCaption, 92);
            _cyclonNoteEffectorUnit = BuildEffectorUnit("NOTE FADER", _cyclonNoteEffector, out _cyclonNoteEffectorCaption, 106);
            _cyclonMirrorUnit = BuildEffectorUnit("MIRROR", _cyclonMirror, out _cyclonMirrorCaption, 84);
            _vsrgLaneCoverUnit = BuildEffectorUnit("LANE COVER", _vsrgLaneCover, out _vsrgLaneCoverCaption, 116);
            _vsrgMirrorUnit = BuildEffectorUnit("MIRROR", _vsrgMirror, out _vsrgMirrorCaption, 84);

            // Core controls flow (compact 2-row grid, always visible)
            _coreRow = CreateDrawerFlowPanel(StudioDesignSystem.Deck, new Padding(0, 2, 0, 2));
            _coreRow.Controls.Add(_modeUnit);
            _coreRow.Controls.Add(_vsrgKeyModeUnit);
            _coreRow.Controls.Add(_vsrgHiSpeedUnit);
            _coreRow.Controls.Add(_vsrgScrollModeUnit);
            _coreRow.Controls.Add(_speedUnit);
            _coreRow.Controls.Add(_cyclonSpeedUnit);
            _coreRow.Controls.Add(_bgaUnit);

            // Drawer toggle strip
            _drawerToggleRow = CreateDrawerFlowPanel(StudioDesignSystem.Deck, new Padding(0, 4, 0, 2));
            _skinsToggleButton = CreateDrawerToggleButton();
            _skinsToggleButton.Click += delegate { ToggleSkinsDrawer(); };
            _effectorsToggleButton = CreateDrawerToggleButton();
            _effectorsToggleButton.Click += delegate { ToggleEffectorsDrawer(); };
            _drawerToggleRow.Controls.Add(_skinsToggleButton);
            _drawerToggleRow.Controls.Add(_effectorsToggleButton);

            // Collapsible SKINS drawer (collapsed by default)
            _skinsDrawer = CreateDrawerFlowPanel(StudioDesignSystem.Lift, new Padding(6, 4, 6, 4));
            _skinsDrawer.Visible = false;
            _skinsDrawer.Controls.Add(_spriteSetUnit);
            _skinsDrawer.Controls.Add(_technikaThemeUnit);
            _skinsDrawer.Controls.Add(_cyclonStageThemeUnit);
            _skinsDrawer.Controls.Add(_vsrgGearUnit);
            _skinsDrawer.Controls.Add(_vsrgNoteUnit);
            _skinsDrawer.Controls.Add(_vsrgCoolbombUnit);
            _skinsDrawer.Controls.Add(_vsrgJudgementUnit);
            _skinsDrawer.Controls.Add(_vsrgComboUnit);

            // Collapsible EFFECTORS drawer (collapsed by default)
            _effectorsDrawer = CreateDrawerFlowPanel(StudioDesignSystem.Lift, new Padding(6, 4, 6, 4));
            _effectorsDrawer.Visible = false;
            _effectorsDrawer.Controls.Add(_scrollUnit);
            _effectorsDrawer.Controls.Add(_faderUnit);
            _effectorsDrawer.Controls.Add(_lineUnit);
            _effectorsDrawer.Controls.Add(_cyclonNoteEffectorUnit);
            _effectorsDrawer.Controls.Add(_cyclonMirrorUnit);
            _effectorsDrawer.Controls.Add(_vsrgLaneCoverUnit);
            _effectorsDrawer.Controls.Add(_vsrgMirrorUnit);

            // Dock=Top stacks in reverse add order: title -> status -> core -> toggles -> skins -> effectors
            _header.Controls.Add(_effectorsDrawer);
            _header.Controls.Add(_skinsDrawer);
            _header.Controls.Add(_drawerToggleRow);
            _header.Controls.Add(_coreRow);
            _header.Controls.Add(_status);
            _header.Controls.Add(_titleLabel);

            EventHandler sync = delegate { SyncHeaderHeight(); };
            _coreRow.Resize += sync;
            _drawerToggleRow.Resize += sync;
            _skinsDrawer.Resize += sync;
            _effectorsDrawer.Resize += sync;
            _titleLabel.Resize += sync;
            _status.Resize += sync;
            _header.Resize += sync;

            Controls.Add(_preview);
            Controls.Add(_header);

            StudioLocale.LanguageChanged += OnLanguageChanged;
            ApplyLocale();

            SelectSpriteStyle(TechnikaSpriteCatalog.Resolve(
                FeatureFlags.PreviewSpriteStyleId, _spriteStyles));
            SelectPersistedPreviewSkins();
            SetProfile(GameplayPreviewProfile.Technika);
            SyncHeaderHeight();
        }

        public bool IsSkinsDrawerExpanded => _skinsExpanded;

        public bool IsEffectorsDrawerExpanded => _effectorsExpanded;

        internal event Action<TechnikaSpriteStyle> SpriteStyleChanged;

        public void ToggleSkinsDrawer()
        {
            _skinsExpanded = !_skinsExpanded;
            _skinsDrawer.Visible = _skinsExpanded;
            UpdateDrawerToggleLabels();
            SyncHeaderHeight();
        }

        public void ToggleEffectorsDrawer()
        {
            _effectorsExpanded = !_effectorsExpanded;
            _effectorsDrawer.Visible = _effectorsExpanded;
            UpdateDrawerToggleLabels();
            SyncHeaderHeight();
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                if (!IsHandleCreated) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (!IsDisposed) ApplyLocale();
                    }));
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                return;
            }
            ApplyLocale();
        }

        private void ApplyLocale()
        {
            TabText = StudioLocale.T("Gameplay Preview", "实时预览");
            Text = TabText;
            _titleLabel.Text = StudioLocale.T("GAMEPLAY PREVIEW", "实时游玩预览");

            _modeCaption.Text = StudioLocale.T("MODE", "模式");
            _vsrgKeyModeCaption.Text = StudioLocale.T("KEYS", "键数");
            _vsrgHiSpeedCaption.Text = StudioLocale.T("HI-SPEED", "下落速度");
            _vsrgScrollModeCaption.Text = StudioLocale.T("SCROLL", "变速模式");
            _speedCaption.Text = StudioLocale.T("SPEED", "扫描速度");
            _cyclonSpeedCaption.Text = StudioLocale.T("SPEED", "音符速度");
            _bgaCaption.Text = "BGA";

            _spriteSetCaption.Text = StudioLocale.T("SPRITE SET", "音符贴图");
            _technikaThemeCaption.Text = StudioLocale.T("STAGE THEME", "舞台主题");
            _cyclonStageThemeCaption.Text = StudioLocale.T("STAGE RING", "判定环主题");
            _vsrgGearCaption.Text = StudioLocale.T("GEAR SKIN", "轨道皮肤");
            _vsrgNoteCaption.Text = StudioLocale.T("NOTE SKIN", "音符皮肤");
            _vsrgCoolbombCaption.Text = StudioLocale.T("COOLBOMB", "打击特效");
            _vsrgJudgementCaption.Text = StudioLocale.T("JUDGEMENT", "判定字体");
            _vsrgComboCaption.Text = StudioLocale.T("COMBO", "连击字体");

            _scrollCaption.Text = StudioLocale.T("TIMELINE", "扫描方向");
            _faderCaption.Text = StudioLocale.T("NOTE FADER", "隐显特效");
            _lineCaption.Text = StudioLocale.T("LINE", "扫描线");
            _cyclonNoteEffectorCaption.Text = StudioLocale.T("NOTE FADER", "隐显特效");
            _cyclonMirrorCaption.Text = StudioLocale.T("MIRROR", "镜像");
            _vsrgLaneCoverCaption.Text = StudioLocale.T("LANE COVER", "遮挡帘");
            _vsrgMirrorCaption.Text = StudioLocale.T("MIRROR", "镜像");

            _importTips.SetToolTip(_browseSpriteRoot, StudioLocale.T("Locate Technika 3 note assets", "选择 Technika 3 音符素材目录"));
            _importTips.SetToolTip(_bgaLoadButton, StudioLocale.T("Load BGA video", "加载 BGA 视频"));

            UpdateDrawerToggleLabels();
            UpdateStatus();
            SyncHeaderHeight();
        }

        private void UpdateDrawerToggleLabels()
        {
            bool isVsrg = _preview != null && _preview.Profile == GameplayPreviewProfile.Vsrg;
            bool isCyclon = _preview != null && _preview.Profile == GameplayPreviewProfile.Cyclon;
            bool customSkins = false;
            if (isVsrg)
            {
                customSkins =
                    (_vsrgGearSkin.SelectedIndex > 0) ||
                    (_vsrgNoteSkin.SelectedIndex > 0) ||
                    (_vsrgCoolbombSkin.SelectedIndex > 0) ||
                    (_vsrgJudgementSkin.SelectedIndex > 0) ||
                    (_vsrgComboSkin.SelectedIndex > 0);
            }
            else if (isCyclon)
            {
                customSkins = _cyclonStageTheme.SelectedIndex > 0;
            }
            else
            {
                bool isDefaultSprite = _spriteSet.SelectedIndex <= 0 ||
                    (_spriteSet.SelectedIndex < _spriteStyles.Count &&
                     (_spriteStyles[_spriteSet.SelectedIndex].IsAuto ||
                      string.Equals(_spriteStyles[_spriteSet.SelectedIndex].Id, "t3:star:0", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(_spriteStyles[_spriteSet.SelectedIndex].Id, "t3:pop:0", StringComparison.OrdinalIgnoreCase)));
                customSkins = !isDefaultSprite || (_technikaTheme.SelectedIndex > 0);
            }

            string skinGlyph = _skinsExpanded ? "▾ " : "▸ ";
            string skinSummary = customSkins
                ? StudioLocale.T("CUSTOM", "自定义")
                : StudioLocale.T("AUTO", "自动");
            _skinsToggleButton.Text = skinGlyph + StudioLocale.T("SKINS", "皮肤设置") + " (" + skinSummary + ")";
            StyleDrawerToggleButton(_skinsToggleButton, _skinsExpanded, customSkins);

            bool activeEffector = isVsrg
                ? (_vsrgLaneCover.SelectedIndex > 0 || _vsrgMirror.SelectedIndex > 0)
                : isCyclon
                    ? (_cyclonNoteEffector.SelectedIndex > 0 || _cyclonMirror.SelectedIndex > 0)
                    : (_scroll.SelectedIndex > 0 || _fader.SelectedIndex > 0 || _line.SelectedIndex > 0);
            string effGlyph = _effectorsExpanded ? "▾ " : "▸ ";
            _effectorsToggleButton.Text = effGlyph + StudioLocale.T("EFFECTORS", "谱面特效") +
                (activeEffector ? StudioLocale.T(" • ON", " • 开") : string.Empty);
            StyleDrawerToggleButton(_effectorsToggleButton, _effectorsExpanded, activeEffector);
        }

        private static void StyleDrawerToggleButton(Button button, bool expanded, bool active)
        {
            button.BackColor = expanded
                ? StudioDesignSystem.WithAlpha(StudioDesignSystem.PulseCyan, 24)
                : StudioDesignSystem.Lift;
            button.ForeColor = (expanded || active)
                ? StudioDesignSystem.PulseCyan
                : StudioDesignSystem.Silver;
            button.FlatAppearance.BorderColor = expanded
                ? StudioDesignSystem.PulseCyan
                : (active ? StudioDesignSystem.WithAlpha(StudioDesignSystem.PulseCyan, 130) : StudioDesignSystem.Border);
        }

        private static FlowLayoutPanel CreateDrawerFlowPanel(Color backColor, Padding padding)
        {
            return new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = backColor,
                Dock = DockStyle.Top,
                FlowDirection = FlowDirection.LeftToRight,
                Margin = Padding.Empty,
                Padding = padding,
                WrapContents = true
            };
        }

        private static Button CreateDrawerToggleButton()
        {
            Button button = StudioDesignSystem.CreateDeckButton(string.Empty);
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.MinimumSize = new Size(0, 24);
            button.Margin = new Padding(0, 0, 6, 2);
            button.Padding = new Padding(8, 1, 8, 1);
            button.Font = StudioDesignSystem.BodyFont(8.5f);
            return button;
        }

        public EditorDocumentContext Document
        {
            get { return _preview.Document; }
        }

        public bool SupportsEditing
        {
            get { return false; }
        }

        public GameplayPreviewProfile Profile
        {
            get { return _preview.Profile; }
        }

        public void Bind(EditorDocumentContext document)
        {
            GameplayPreviewProfile profile = document == null
                ? GameplayPreviewProfile.Technika
                : GameplayPreviewProfileResolver.Suggest(document.Model).Profile;
            _updatingModeUi = true;
            try
            {
                _modeSelector.SelectedIndex = 0; // AUTO
                _vsrgKeyMode.SelectedIndex = 0;  // AUTO
                _preview.VsrgGameStyleOverride = null;
                _preview.VsrgKeyCountOverride = null;
            }
            finally
            {
                _updatingModeUi = false;
            }
            double speed = SyncScrollSpeedControl(document);
            _preview.Bind(document, profile, speed);
            SyncModeControlVisibility();
            UpdateStatus();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StudioLocale.LanguageChanged -= OnLanguageChanged;
                Interlocked.Increment(ref _spriteStyleLoadGeneration);
                for (int i = 0; i < _importButtons.Count; i++)
                {
                    if (_importButtons[i] != null && !_importButtons[i].IsDisposed)
                    {
                        _importButtons[i].Image = null;
                    }
                }
                _importButtons.Clear();
                if (_sharedImportIcon != null)
                {
                    _sharedImportIcon.Dispose();
                    _sharedImportIcon = null;
                }
                _importTips?.Dispose();
            }
            base.Dispose(disposing);
        }

        public void ConfirmTechnikaProfile()
        {
            SetProfile(GameplayPreviewProfile.Technika);
        }

        public void UseGenericProfile()
        {
            SetProfile(GameplayPreviewProfile.Generic);
        }

        public void RefreshPlayback()
        {
            if (!IsPlaybackVisible())
            {
                return;
            }

            if (_playbackFrameIntervalMilliseconds <= 0.0)
            {
                int hz = DJMaxEditor.Controls.Editor.DisplayRefreshRate.GetFor(this);
                _playbackFrameIntervalMilliseconds = (1000.0 / Math.Max(60, hz)) * 0.70;
            }

            double elapsed = _playbackClock.Elapsed.TotalMilliseconds;
            if (elapsed - _lastPlaybackFrameMilliseconds < _playbackFrameIntervalMilliseconds)
            {
                return;
            }

            _lastPlaybackFrameMilliseconds = elapsed;
            _preview.RefreshPlayback();
            if (elapsed - _lastStatusUpdateMilliseconds >= StatusUpdateIntervalMilliseconds)
            {
                _lastStatusUpdateMilliseconds = elapsed;
                UpdateStatus();
            }
        }

        public void RefreshPlaybackImmediately()
        {
            if (!IsPlaybackVisible())
            {
                return;
            }

            double elapsed = _playbackClock.Elapsed.TotalMilliseconds;
            _lastPlaybackFrameMilliseconds = elapsed;
            _lastStatusUpdateMilliseconds = elapsed;
            _preview.RefreshPlayback(synchronousBga: true);
            UpdateStatus();
        }

        internal void FlushPendingPaint()
        {
            if (IsPlaybackVisible() && _preview != null && !_preview.IsDisposed && _preview.IsHandleCreated)
            {
                _preview.Update();
            }
        }

        public void RefreshTopology()
        {
            _preview.RefreshTopology();
            UpdateStatus();
        }

        internal static double DetectScrollSpeed(PlayerData model)
        {
            if (model == null || model.SourceFormat != ChartFormat.TrailerRespectV)
            {
                return 1.0;
            }
            TrackData speedTrack = null;
            foreach (TrackData track in model.Tracks)
            {
                if (track.Idx == 19)
                {
                    speedTrack = track;
                    break;
                }
            }
            if (speedTrack == null)
            {
                return 1.0;
            }
            foreach (EventData marker in speedTrack.Events)
            {
                if (marker.EventType != EventType.Note)
                {
                    continue;
                }
                if (marker.Attribute == 1)
                {
                    return 0.5;
                }
                if (marker.Attribute == 2)
                {
                    return 2.0;
                }
                return 1.0;
            }
            return 1.0;
        }

        private static double SpeedAtIndex(int index)
        {
            switch (index)
            {
                case 0:
                    return 0.5;
                case 2:
                    return 2.0;
                default:
                    return 1.0;
            }
        }

        private static int IndexForSpeed(double speed)
        {
            if (speed < 0.75)
            {
                return 0;
            }
            return speed > 1.5 ? 2 : 1;
        }

        private double SyncScrollSpeedControl(EditorDocumentContext document)
        {
            bool auto = document != null &&
                document.Model.SourceFormat == ChartFormat.TrailerRespectV;
            double speed = auto ? DetectScrollSpeed(document.Model) : SpeedAtIndex(_manualSpeedIndex);

            _updatingSpeed = true;
            try
            {
                _speed.Enabled = !auto;
                _speed.SelectedIndex = auto ? IndexForSpeed(speed) : _manualSpeedIndex;
            }
            finally
            {
                _updatingSpeed = false;
            }
            return speed;
        }

        private void SetProfile(GameplayPreviewProfile profile)
        {
            if (profile == GameplayPreviewProfile.Technika &&
                _preview.Document != null &&
                GameplayPreviewProfileResolver.Suggest(_preview.Document.Model).Profile !=
                    GameplayPreviewProfile.Technika)
            {
                GameplayPreviewProfile suggested =
                    GameplayPreviewProfileResolver.Suggest(_preview.Document.Model).Profile;
                profile = suggested == GameplayPreviewProfile.Vsrg
                    ? GameplayPreviewProfile.Vsrg
                    : suggested == GameplayPreviewProfile.Cyclon
                        ? GameplayPreviewProfile.Cyclon
                        : GameplayPreviewProfile.Generic;
            }
            _preview.SetProfile(profile);
            SyncModeControlVisibility();
            UpdateStatus();
        }

        private void ApplyModeSelection(int index)
        {
            switch (index)
            {
                case 0: // AUTO
                    _preview.VsrgGameStyleOverride = null;
                    GameplayPreviewProfile autoProfile = _preview.Document == null
                        ? GameplayPreviewProfile.Technika
                        : GameplayPreviewProfileResolver.Suggest(_preview.Document.Model).Profile;
                    _preview.SetProfile(autoProfile);
                    break;
                case 1: // TECHNIKA
                    _preview.VsrgGameStyleOverride = null;
                    _preview.SetProfile(GameplayPreviewProfile.Technika);
                    break;
                case 2: // CYCLON
                    _preview.VsrgGameStyleOverride = null;
                    _preview.SetProfile(GameplayPreviewProfile.Cyclon);
                    break;
                case 3: // RESPECT V
                    _preview.VsrgGameStyleOverride = VsrgGameStyle.DjmaxRespectV;
                    _preview.SetProfile(GameplayPreviewProfile.Vsrg);
                    break;
                case 4: // TRILOGY
                    _preview.VsrgGameStyleOverride = VsrgGameStyle.DjmaxTrilogy;
                    _preview.SetProfile(GameplayPreviewProfile.Vsrg);
                    break;
                case 5: // EZ2ON
                    _preview.VsrgGameStyleOverride = VsrgGameStyle.Ez2OnReboot;
                    _preview.SetProfile(GameplayPreviewProfile.Vsrg);
                    break;
            }
            SyncModeControlVisibility();
            UpdateStatus();
        }

        private void SyncModeControlVisibility()
        {
            bool isVsrg = _preview.Profile == GameplayPreviewProfile.Vsrg;
            bool isCyclon = _preview.Profile == GameplayPreviewProfile.Cyclon;
            bool isTechnika = !isVsrg && !isCyclon;

            _spriteSetUnit.Visible = isTechnika;
            _technikaThemeUnit.Visible = isTechnika;
            _scrollUnit.Visible = isTechnika;
            _faderUnit.Visible = isTechnika;
            _lineUnit.Visible = isTechnika;
            _speedUnit.Visible = isTechnika;

            _cyclonSpeedUnit.Visible = isCyclon;
            _cyclonStageThemeUnit.Visible = isCyclon;
            _cyclonNoteEffectorUnit.Visible = isCyclon;
            _cyclonMirrorUnit.Visible = isCyclon;

            _vsrgKeyModeUnit.Visible = isVsrg;
            _vsrgHiSpeedUnit.Visible = isVsrg;
            _vsrgScrollModeUnit.Visible = isVsrg;
            _vsrgLaneCoverUnit.Visible = isVsrg;
            _vsrgMirrorUnit.Visible = isVsrg;
            _vsrgGearUnit.Visible = isVsrg;
            _vsrgNoteUnit.Visible = isVsrg;
            _vsrgCoolbombUnit.Visible = isVsrg;
            _vsrgJudgementUnit.Visible = isVsrg;
            _vsrgComboUnit.Visible = isVsrg;

            UpdateDrawerToggleLabels();
            SyncHeaderHeight();
        }

        private void SyncCyclonControlsFromPreview()
        {
            _updatingModeUi = true;
            try
            {
                if (_cyclonSpeed.SelectedIndex != _preview.CyclonSpeedIndex &&
                    _preview.CyclonSpeedIndex >= 0 &&
                    _preview.CyclonSpeedIndex < _cyclonSpeed.Items.Count)
                {
                    _cyclonSpeed.SelectedIndex = _preview.CyclonSpeedIndex;
                }
            }
            finally
            {
                _updatingModeUi = false;
            }
        }

        private void SyncVsrgControlsFromPreview()
        {
            _updatingModeUi = true;
            try
            {
                int idx = IndexForVsrgSpeed(_preview.VsrgHiSpeed);
                if (idx >= 0 && _vsrgHiSpeed.SelectedIndex != idx)
                {
                    _vsrgHiSpeed.SelectedIndex = idx;
                }
            }
            finally
            {
                _updatingModeUi = false;
            }
        }

        private static readonly double[] VsrgSpeedPresets =
        {
            1.0, 1.5, 2.0, 2.5, 3.0, 3.5, 4.0, 4.5, 5.0, 5.5, 6.0, 7.0, 8.0, 9.0
        };

        private static double VsrgSpeedAtIndex(int index)
        {
            if (index < 0 || index >= VsrgSpeedPresets.Length) return 3.5;
            return VsrgSpeedPresets[index];
        }

        private static int IndexForVsrgSpeed(double speed)
        {
            int best = 5;
            double bestDist = double.MaxValue;
            for (int i = 0; i < VsrgSpeedPresets.Length; i++)
            {
                double dist = Math.Abs(VsrgSpeedPresets[i] - speed);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = i;
                }
            }
            return best;
        }

        internal void SelectTechnikaSpriteStyle(string styleId)
        {
            if (_spriteStyles == null || _spriteStyles.Count == 0)
            {
                return;
            }
            TechnikaSpriteStyle resolved = TechnikaSpriteCatalog.Resolve(styleId, _spriteStyles);
            if (resolved == null)
            {
                return;
            }
            int index = IndexOfSpriteStyle(resolved.Id);
            if (index >= 0)
            {
                _updatingSpriteSet = true;
                try
                {
                    _spriteSet.SelectedIndex = index;
                }
                finally
                {
                    _updatingSpriteSet = false;
                }
            }
            ApplySpriteStyle(resolved, notifyListeners: false);
        }

        private void ApplySpriteStyle(TechnikaSpriteStyle style, bool notifyListeners = true)
        {
            FeatureFlags.SetPreviewSpriteStyleId(style.Id);

            _status.Text = StudioLocale.T("LOADING  ", "正在加载  ") + style.DisplayName.ToUpperInvariant();
            _status.ForeColor = StudioDesignSystem.Muted;
            UpdateDrawerToggleLabels();

            int generation = Interlocked.Increment(ref _spriteStyleLoadGeneration);
            var thread = new Thread(delegate ()
            {
                TechnikaNoteSprites sprites = null;
                try
                {
                    sprites = TechnikaNoteSprites.ForStyle(style);
                    sprites.Warm();
                }
                catch (Exception ex)
                {
                    if (sprites != null)
                    {
                        sprites.Dispose();
                        sprites = null;
                    }
                    DJMaxEditor.Diagnostics.DiagnosticLog.Exception("preview.spritestyle", ex);
                }

                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed || Disposing ||
                            generation != Volatile.Read(ref _spriteStyleLoadGeneration))
                        {
                            if (sprites != null)
                            {
                                sprites.Dispose();
                            }
                            return;
                        }
                        if (sprites != null)
                        {
                            if (!_preview.ApplySpriteStyle(style, sprites))
                            {
                                sprites.Dispose();
                            }
                        }
                        else
                        {
                            _preview.SpriteStyleId = style.Id;
                        }
                        SyncEditorSpriteStyle(style);
                        if (notifyListeners)
                        {
                            TechnikaSpriteStyle effective = (style == null || style.IsAuto)
                                ? TechnikaSpriteCatalog.Resolve(TechnikaSpriteStyle.AutoId, _spriteStyles)
                                : style;
                            SpriteStyleChanged?.Invoke(effective);
                        }
                        UpdateStatus();
                    }));
                }
                catch (InvalidOperationException)
                {
                    if (sprites != null)
                    {
                        sprites.Dispose();
                    }
                }
            });
            thread.IsBackground = true;
            thread.Name = "SpriteStyleLoad";
            thread.Start();
        }

        private void BrowseSpriteRoot()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = StudioLocale.T(
                    "Locate the DJMax Technika 3 MainGame folder (the one containing 'note' and 'CoolBomb').",
                    "请选择 DJMax Technika 3 的 MainGame 目录（包含 'note' 与 'CoolBomb' 子目录）。");
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
                string root = TechnikaSpriteCatalog.ResolveMainGameRoot(dialog.SelectedPath);
                FeatureFlags.SetTechnika3AssetPath(root ?? dialog.SelectedPath);
            }
            RebuildSpriteCatalog();
        }

        private void RebuildSpriteCatalog()
        {
            string currentId = _spriteSet.SelectedIndex >= 0
                ? _spriteStyles[_spriteSet.SelectedIndex].Id
                : FeatureFlags.PreviewSpriteStyleId;
            _spriteStyles = new List<TechnikaSpriteStyle>(TechnikaSpriteCatalog.Build());
            TechnikaSpriteStyle resolved = TechnikaSpriteCatalog.Resolve(currentId, _spriteStyles);

            _updatingSpriteSet = true;
            try
            {
                _spriteSet.Items.Clear();
                for (int i = 0; i < _spriteStyles.Count; i++)
                {
                    _spriteSet.Items.Add(_spriteStyles[i].DisplayName);
                }
                _spriteSet.SelectedIndex = IndexOfSpriteStyle(resolved.Id);
            }
            finally
            {
                _updatingSpriteSet = false;
            }

            _preview.ApplySpriteStyle(resolved);
            SyncEditorSpriteStyle(resolved);
            UpdateDrawerToggleLabels();
            UpdateStatus();
        }

        private void SelectSpriteStyle(TechnikaSpriteStyle style)
        {
            int index = IndexOfSpriteStyle(style.Id);
            if (index < 0)
            {
                return;
            }
            _updatingSpriteSet = true;
            try
            {
                _spriteSet.SelectedIndex = index;
            }
            finally
            {
                _updatingSpriteSet = false;
            }
            _preview.ApplySpriteStyle(style);
            SyncEditorSpriteStyle(style);
            UpdateDrawerToggleLabels();
        }

        private void SyncEditorSpriteStyle(TechnikaSpriteStyle style)
        {
            TechnikaSpriteStyle effective = (style == null || style.IsAuto)
                ? TechnikaSpriteCatalog.Resolve(TechnikaSpriteStyle.AutoId, _spriteStyles)
                : style;
            string noteRoot = (effective == null || effective.IsPackaged)
                ? null
                : effective.NoteRoot;
            DJMaxEditor.Controls.Editor.Renderers.TechnikaHdAssets.ApplySpriteDirectory(noteRoot);
        }

        private int IndexOfSpriteStyle(string id)
        {
            for (int i = 0; i < _spriteStyles.Count; i++)
            {
                if (string.Equals(_spriteStyles[i].Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }

        private void UpdateStatus()
        {
            if (_preview == null || _preview.Document == null)
            {
                _status.Text = StudioLocale.T("NO DOCUMENT", "未打开谱面");
                _status.ForeColor = StudioDesignSystem.Muted;
                return;
            }
            string source = string.Empty;
            if (_preview.Profile == GameplayPreviewProfile.Technika)
            {
                source = "  |  " + _preview.SpriteSourceLabel;
                if (!string.Equals(_preview.TechnikaStageThemeId,
                    TechnikaStageThemeDescriptor.DefaultId, StringComparison.OrdinalIgnoreCase))
                {
                    source += "  |  " + _preview.TechnikaStageThemeLabel;
                }
            }
            string bga = string.Empty;
            if (_preview.BgaIsOpen)
            {
                bga = _preview.BgaEnabled
                    ? "  |  BGA ON"
                    : "  |  BGA OFF";
                if (!string.IsNullOrEmpty(_preview.BgaStatusText))
                {
                    bga += "  " + _preview.BgaStatusText;
                }
            }

            _status.Text = _preview.ProjectionStatus +
                "  |  TICK " + _preview.CurrentTick +
                source +
                bga +
                (_preview.DiagnosticCount == 0
                    ? string.Empty
                    : "  |  " + _preview.DiagnosticCount + StudioLocale.T(" WARNING(S)", " 条警告"));
            _status.ForeColor = _preview.DiagnosticCount == 0
                ? StudioDesignSystem.Muted
                : StudioDesignSystem.SignalAmber;
        }

        private void SyncBgaToggleUi()
        {
            _bgaToggle.Enabled = true;
            _bgaLoadButton.Enabled = true;
            int want = _preview.BgaEnabled ? 0 : 1;
            if (_bgaToggle.SelectedIndex == want)
            {
                return;
            }
            _updatingBga = true;
            try
            {
                _bgaToggle.SelectedIndex = want;
            }
            finally
            {
                _updatingBga = false;
            }
        }

        private void BrowseBga()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Filter =
                    "Video|*.mp4;*.wmv;*.avi;*.mkv;*.mov;*.bik|" +
                    "Technika preview (Bink)|*.bik;*.bik2;*.bk2|" +
                    "All files|*.*";
                dialog.Title = StudioLocale.T("Load BGA video", "加载 BGA 视频");
                if (_preview.Document != null &&
                    !string.IsNullOrEmpty(_preview.Document.SourcePath))
                {
                    try
                    {
                        dialog.InitialDirectory =
                            Path.GetDirectoryName(_preview.Document.SourcePath);
                    }
                    catch (Exception)
                    {
                    }
                }

                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                _ = _preview.LoadBgaAsync(dialog.FileName);
            }
        }

        private bool IsPlaybackVisible()
        {
            return !IsDisposed && Visible && _preview.Visible;
        }

        private void SyncHeaderHeight()
        {
            if (_header == null) return;
            int height = _header.Padding.Vertical +
                _titleLabel.Height +
                _status.Height +
                _coreRow.Height +
                _drawerToggleRow.Height +
                (_skinsDrawer.Visible ? _skinsDrawer.Height + 2 : 0) +
                (_effectorsDrawer.Visible ? _effectorsDrawer.Height + 2 : 0) +
                2;
            if (_header.Height != height)
            {
                _header.Height = height;
            }
        }

        private static Control BuildEffectorUnit(
            string caption,
            Control editor,
            out Label captionLabel,
            int editorWidth = 116,
            int extraRight = 0,
            int unitHeight = 38,
            Control extra = null)
        {
            var unit = new Panel
            {
                BackColor = Color.Transparent,
                Margin = new Padding(0, 1, 8, 2),
                Size = new Size(editorWidth + extraRight + (extra != null ? extra.Width + 2 : 0), unitHeight)
            };
            captionLabel = new Label
            {
                AutoSize = true,
                Font = StudioDesignSystem.BodyFont(8f),
                ForeColor = StudioDesignSystem.Muted,
                Location = new Point(0, 0),
                Text = caption
            };
            editor.Location = new Point(0, 15);
            if (editorWidth > 0 && editor.Width != editorWidth)
            {
                editor.Width = editorWidth;
            }
            unit.Controls.Add(captionLabel);
            unit.Controls.Add(editor);
            if (extra != null)
            {
                extra.Location = new Point(editor.Width + 2, 15);
                unit.Controls.Add(extra);
            }
            return unit;
        }

        private StudioDropdown BuildSkinCombo(
            IList<RespectVSkinDescriptor> list,
            RespectVSkinKind kind,
            Action<string> persistId)
        {
            var names = new object[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                names[i] = list[i].PickerDisplayName;
            }
            StudioDropdown combo = BuildEffectorCombo(names);
            combo.SelectedIndexChanged += delegate
            {
                if (_updatingSkinUi || combo.SelectedIndex < 0 || combo.SelectedIndex >= list.Count)
                {
                    return;
                }
                RespectVSkinDescriptor picked = list[combo.SelectedIndex];
                persistId(picked.Id);
                _preview.ApplyVsrgSkinSelection(kind, picked.Id);
                UpdateDrawerToggleLabels();
                UpdateStatus();
            };
            return combo;
        }

        private void SelectPersistedPreviewSkins()
        {
            _updatingSkinUi = true;
            try
            {
                TechnikaStageThemeDescriptor stage = TechnikaStageThemeCatalog.Resolve(
                    FeatureFlags.PreviewTechnikaThemeId, _technikaThemes);
                for (int i = 0; i < _technikaThemes.Count; i++)
                {
                    if (string.Equals(_technikaThemes[i].Id, stage.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        _technikaTheme.SelectedIndex = i;
                        break;
                    }
                }
                _preview.ApplyTechnikaStageTheme(stage);

                _vsrgGearSkin.SelectedIndex = _respectVSkinCatalog.IndexOfId(
                    RespectVSkinKind.Gear, FeatureFlags.PreviewVsrgGearSkinId);
                _vsrgNoteSkin.SelectedIndex = _respectVSkinCatalog.IndexOfId(
                    RespectVSkinKind.Note, FeatureFlags.PreviewVsrgNoteSkinId);
                _vsrgCoolbombSkin.SelectedIndex = _respectVSkinCatalog.IndexOfId(
                    RespectVSkinKind.Coolbomb, FeatureFlags.PreviewVsrgCoolbombSkinId);
                _vsrgJudgementSkin.SelectedIndex = _respectVSkinCatalog.IndexOfId(
                    RespectVSkinKind.Judgement, FeatureFlags.PreviewVsrgJudgementSkinId);
                _vsrgComboSkin.SelectedIndex = _respectVSkinCatalog.IndexOfId(
                    RespectVSkinKind.Combo, FeatureFlags.PreviewVsrgComboSkinId);
            }
            finally
            {
                _updatingSkinUi = false;
            }
            UpdateDrawerToggleLabels();
        }

        public void ApplyFullSkinSet(string themeKey)
        {
            RespectVSkinCatalog.FullSkinSetSelection set = _respectVSkinCatalog.ResolveFullSetForTheme(themeKey);
            if (set == null)
            {
                return;
            }

            FeatureFlags.SetPreviewVsrgGearSkinId(set.GearId);
            FeatureFlags.SetPreviewVsrgNoteSkinId(set.NoteId);
            FeatureFlags.SetPreviewVsrgCoolbombSkinId(set.CoolbombId);
            FeatureFlags.SetPreviewVsrgJudgementSkinId(set.JudgementId);
            FeatureFlags.SetPreviewVsrgComboSkinId(set.ComboId);

            _updatingSkinUi = true;
            try
            {
                _vsrgGearSkin.SelectedIndex = _respectVSkinCatalog.IndexOfId(RespectVSkinKind.Gear, set.GearId);
                _vsrgNoteSkin.SelectedIndex = _respectVSkinCatalog.IndexOfId(RespectVSkinKind.Note, set.NoteId);
                _vsrgCoolbombSkin.SelectedIndex = _respectVSkinCatalog.IndexOfId(RespectVSkinKind.Coolbomb, set.CoolbombId);
                _vsrgJudgementSkin.SelectedIndex = _respectVSkinCatalog.IndexOfId(RespectVSkinKind.Judgement, set.JudgementId);
                _vsrgComboSkin.SelectedIndex = _respectVSkinCatalog.IndexOfId(RespectVSkinKind.Combo, set.ComboId);

                if (!string.IsNullOrWhiteSpace(set.TechnikaStageThemeId))
                {
                    TechnikaStageThemeDescriptor stage = TechnikaStageThemeCatalog.Resolve(
                        set.TechnikaStageThemeId, _technikaThemes);
                    if (stage != null && !stage.IsDefault)
                    {
                        FeatureFlags.SetPreviewTechnikaThemeId(stage.Id);
                        for (int i = 0; i < _technikaThemes.Count; i++)
                        {
                            if (string.Equals(_technikaThemes[i].Id, stage.Id, StringComparison.OrdinalIgnoreCase))
                            {
                                _technikaTheme.SelectedIndex = i;
                                break;
                            }
                        }
                        _preview.ApplyTechnikaStageTheme(stage);
                    }
                }
            }
            finally
            {
                _updatingSkinUi = false;
            }

            _preview.ApplyVsrgSkinSet(
                set.GearId,
                set.NoteId,
                set.CoolbombId,
                set.JudgementId,
                set.ComboId);
            UpdateDrawerToggleLabels();
            UpdateStatus();
        }

        private static StudioDropdown BuildEffectorCombo(object[] items)
        {
            var combo = new StudioDropdown();
            combo.Items.AddRange(items);
            combo.SelectedIndex = 0;
            return combo;
        }

        private Button CreateImportButton()
        {
            if (_sharedImportIcon == null)
            {
                _sharedImportIcon = Resources.preview_import;
            }
            Button button = StudioDesignSystem.CreateDeckButton(string.Empty);
            button.Size = new Size(24, 21);
            button.Padding = Padding.Empty;
            button.Image = _sharedImportIcon;
            button.ImageAlign = ContentAlignment.MiddleCenter;
            _importButtons.Add(button);
            return button;
        }
    }
}
