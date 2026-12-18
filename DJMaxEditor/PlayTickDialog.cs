using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using DJMaxEditor.DJMax;
using DJMaxEditor.Modes;
using DJMaxEditor.UI;

namespace DJMaxEditor
{
    public enum PlayPositionFocus
    {
        Tick = 0,
        Time = 1
    }

    /// <summary>
    /// Dark-themed, DPI-safe transport seek dialog opened when clicking the Time or TICK
    /// readout in the top transport bar. Synchronizes Time (mm:ss.fff), native Tick, and
    /// Bar/BPM in real time via <see cref="TempoTimeMap"/> and supports both Play and Jump.
    /// </summary>
    public partial class PlayTickDialog : Form
    {
        private readonly TempoTimeMap _timeMap;
        private readonly int _maxTick;
        private readonly PlayPositionFocus _initialFocus;

        private readonly Panel _headerPanel;
        private readonly Panel _headerAccent;
        private readonly Label _headerTitle;
        private readonly Label _headerMeta;
        private readonly Label _timeLabel;
        private readonly TextBox _timeBox;
        private readonly Label _tickLabel;
        private readonly TextBox _tickBox;
        private readonly Label _statusLabel;
        private readonly Button _playButton;
        private readonly Button _jumpButton;
        private readonly Button _cancelButton;

        private bool _syncing;
        private int _resolvedTick;
        private bool _inputValid = true;

        public string SetTick
        {
            get { return _resolvedTick.ToString(CultureInfo.InvariantCulture); }
            set
            {
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed >= 0)
                {
                    SetTickInternal(parsed, updateTickBox: true, updateTimeBox: true);
                }
            }
        }

        public int TargetTick => _resolvedTick;

        public bool ShouldAutoPlay { get; private set; } = true;

        public PlayTickDialog(int tick)
            : this(tick, null, PlayPositionFocus.Tick)
        {
        }

        public PlayTickDialog(int tick, PlayerData model, PlayPositionFocus initialFocus)
        {
            InitializeComponent();

            _timeMap = TempoTimeMap.Build(model);
            _maxTick = model != null ? Math.Max(0, model.MaxTick) : 0;
            _initialFocus = initialFocus;
            _resolvedTick = Math.Max(0, Math.Min(tick, PlayerData.MaxSafeTick));

            Text = initialFocus == PlayPositionFocus.Time
                ? StudioLocale.T("Jump to Time", "跳转到时间")
                : StudioLocale.T("Jump to Tick", "跳转到 Tick");

            BackColor = StudioDesignSystem.Deck;
            ForeColor = StudioDesignSystem.Frost;
            Font = StudioDesignSystem.BodyFont(9f);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                BackColor = StudioDesignSystem.Deck
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52f));

            // 1. Header strip with cyan accent and live Bar / BPM badge.
            _headerPanel = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = StudioDesignSystem.Void,
                Padding = Padding.Empty,
                Margin = Padding.Empty
            };
            _headerAccent = new Panel
            {
                Dock = DockStyle.Left,
                Width = 3,
                BackColor = StudioDesignSystem.PulseCyan
            };
            _headerTitle = new Label
            {
                AutoSize = true,
                Font = StudioDesignSystem.DisplayFont(9.5f, FontStyle.Bold),
                ForeColor = StudioDesignSystem.Frost,
                BackColor = Color.Transparent,
                Location = new Point(16, 7),
                Text = initialFocus == PlayPositionFocus.Time
                    ? StudioLocale.T("JUMP TO TIME", "跳转到指定时间")
                    : StudioLocale.T("JUMP TO TICK", "跳转到指定 TICK")
            };
            _headerMeta = new Label
            {
                AutoSize = true,
                Font = StudioDesignSystem.UtilityFont(8.25f),
                ForeColor = StudioDesignSystem.PulseCyan,
                BackColor = Color.Transparent,
                Location = new Point(16, 26),
                Text = string.Empty
            };
            _headerPanel.Controls.Add(_headerTitle);
            _headerPanel.Controls.Add(_headerMeta);
            _headerPanel.Controls.Add(_headerAccent);
            _headerPanel.Paint += (s, e) =>
            {
                using (var pen = new Pen(StudioDesignSystem.Border))
                {
                    e.Graphics.DrawLine(pen, 0, _headerPanel.Height - 1, _headerPanel.Width, _headerPanel.Height - 1);
                }
            };

            // 2. Body form grid (DPI-safe TableLayoutPanel, zero overlapping labels/boxes).
            var body = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 3,
                Padding = new Padding(16, 14, 16, 8),
                Margin = Padding.Empty,
                BackColor = StudioDesignSystem.Deck
            };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128f));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            _timeLabel = CreateFieldLabel(StudioLocale.T("TIME (mm:ss.fff)", "时间 (分:秒.毫秒)"));
            _timeBox = CreateMonoInputBox();
            _timeBox.TextChanged += TimeBox_TextChanged;

            _tickLabel = CreateFieldLabel(StudioLocale.T("TICK (native)", "刻度 (TICK)"));
            _tickBox = CreateMonoInputBox();
            _tickBox.TextChanged += TickBox_TextChanged;

            _statusLabel = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = StudioDesignSystem.BodyFont(8.25f),
                ForeColor = StudioDesignSystem.Muted,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 4, 0, 0)
            };

            body.Controls.Add(_timeLabel, 0, 0);
            body.Controls.Add(WrapInput(_timeBox), 1, 0);
            body.Controls.Add(_tickLabel, 0, 1);
            body.Controls.Add(WrapInput(_tickBox), 1, 1);
            body.Controls.Add(_statusLabel, 0, 2);
            body.SetColumnSpan(_statusLabel, 2);

            // 3. Footer button deck.
            var footer = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Padding = new Padding(12, 10, 14, 10),
                Margin = Padding.Empty,
                BackColor = StudioDesignSystem.Void
            };
            footer.Paint += (s, e) =>
            {
                using (var pen = new Pen(StudioDesignSystem.Border))
                {
                    e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
                }
            };

            _playButton = CreateActionButton(StudioLocale.T("Play", "播放"), primary: true);
            _playButton.Click += (s, e) => Confirm(autoPlay: true);

            _jumpButton = CreateActionButton(StudioLocale.T("Jump", "跳转"), primary: false);
            _jumpButton.Click += (s, e) => Confirm(autoPlay: false);

            _cancelButton = CreateActionButton(StudioLocale.T("Cancel", "取消"), primary: false);
            _cancelButton.Click += (s, e) =>
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };

            // RightToLeft order: rightmost first -> Play, Jump, Cancel (visual: Cancel | Jump | Play).
            footer.Controls.Add(_playButton);
            footer.Controls.Add(_jumpButton);
            footer.Controls.Add(_cancelButton);

            root.Controls.Add(_headerPanel, 0, 0);
            root.Controls.Add(body, 0, 1);
            root.Controls.Add(footer, 0, 2);
            Controls.Add(root);

            AcceptButton = _playButton;
            CancelButton = _cancelButton;

            StudioTheme.TryApplyDarkTitleBar(this);
            SetTickInternal(_resolvedTick, updateTickBox: true, updateTimeBox: true);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            StudioTheme.TryApplyDarkTitleBar(this);

            TextBox focusTarget = _initialFocus == PlayPositionFocus.Time ? _timeBox : _tickBox;
            focusTarget.Focus();
            focusTarget.SelectAll();
        }

        private void Confirm(bool autoPlay)
        {
            if (!_inputValid)
            {
                return;
            }
            ShouldAutoPlay = autoPlay;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void TickBox_TextChanged(object sender, EventArgs e)
        {
            if (_syncing) return;

            string raw = (_tickBox.Text ?? string.Empty).Trim();
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tick) && tick >= 0)
            {
                int clamped = Math.Min(tick, PlayerData.MaxSafeTick);
                SetTickInternal(clamped, updateTickBox: false, updateTimeBox: true);
            }
            else
            {
                SetInvalidState(StudioLocale.T(
                    "Enter a non-negative integer tick (e.g. 0 or 3144).",
                    "请输入非负整数 Tick（例如 0 或 3144）。"));
            }
        }

        private void TimeBox_TextChanged(object sender, EventArgs e)
        {
            if (_syncing) return;

            if (TryParseTimeToMs(_timeBox.Text, out double ms))
            {
                double exactTick = _timeMap.MsToTick(ms);
                int rounded = (int)Math.Max(0.0, Math.Min(PlayerData.MaxSafeTick, Math.Round(exactTick)));
                SetTickInternal(rounded, updateTickBox: true, updateTimeBox: false);
            }
            else
            {
                SetInvalidState(StudioLocale.T(
                    "Format: mm:ss.fff, mm:ss, or seconds (e.g. 01:12.500 or 72.5).",
                    "格式：mm:ss.fff、mm:ss 或秒数（例如 01:12.500 或 72.5）。"));
            }
        }

        private void SetTickInternal(int tick, bool updateTickBox, bool updateTimeBox)
        {
            _syncing = true;
            try
            {
                _resolvedTick = Math.Max(0, Math.Min(tick, PlayerData.MaxSafeTick));
                double ms = Math.Max(0.0, _timeMap.TickToMs(_resolvedTick));

                if (updateTickBox)
                {
                    _tickBox.Text = _resolvedTick.ToString(CultureInfo.InvariantCulture);
                }
                if (updateTimeBox)
                {
                    _timeBox.Text = FormatTimeMs(ms);
                }

                double bpm = _timeMap.BpmAtTick(_resolvedTick);
                int tpm = Math.Max(1, _timeMap.NativeTicksPerMeasure);
                int bar = _resolvedTick / tpm;
                double beatInBar = (_resolvedTick % tpm) / TempoTimeMap.NativeTicksPerBeat;
                _headerMeta.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "BAR {0:000} + {1:0.00}b  ·  {2:0.#} BPM",
                    bar,
                    beatInBar,
                    bpm);

                if (_maxTick > 0)
                {
                    double maxMs = Math.Max(0.0, _timeMap.TickToMs(_maxTick));
                    _statusLabel.Text = string.Format(
                        CultureInfo.InvariantCulture,
                        StudioLocale.T("Chart range: 0 .. {0} ticks ({1})  ·  Enter = Play", "谱面范围: 0 .. {0} ({1})  ·  回车=播放"),
                        _maxTick,
                        FormatTimeMs(maxMs));
                }
                else
                {
                    _statusLabel.Text = StudioLocale.T("Enter = Play  ·  Esc = Cancel", "回车 = 播放  ·  Esc = 取消");
                }
                _statusLabel.ForeColor = StudioDesignSystem.Muted;
                _inputValid = true;
                _playButton.Enabled = true;
                _jumpButton.Enabled = true;
            }
            finally
            {
                _syncing = false;
            }
        }

        private void SetInvalidState(string message)
        {
            _inputValid = false;
            _statusLabel.Text = message;
            _statusLabel.ForeColor = StudioDesignSystem.FaultRed;
            _playButton.Enabled = false;
            _jumpButton.Enabled = false;
        }

        private const double MaxFormatMilliseconds = 359999999999.0; // 99999:59:59.999

        /// <summary>Formats wall-clock milliseconds as <c>mm:ss.fff</c> (or <c>hh:mm:ss.fff</c> at &gt;= 1 hour).</summary>
        public static string FormatTimeMs(double milliseconds)
        {
            if (double.IsNaN(milliseconds) || double.IsInfinity(milliseconds) || milliseconds <= 0.0)
            {
                return "00:00.000";
            }

            double clamped = Math.Min(milliseconds, MaxFormatMilliseconds);
            long totalMs = (long)Math.Round(clamped);
            long ms = totalMs % 1000L;
            long totalSec = totalMs / 1000L;
            long sec = totalSec % 60L;
            long totalMin = totalSec / 60L;
            long min = totalMin % 60L;
            long hours = totalMin / 60L;

            if (hours > 0)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "{0:D2}:{1:D2}:{2:D2}.{3:D3}",
                    hours, min, sec, ms);
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "{0:D2}:{1:D2}.{2:D3}",
                min, sec, ms);
        }

        /// <summary>
        /// Parses user-entered time strings: <c>mm:ss.fff</c>, <c>mm:ss</c>, <c>hh:mm:ss.fff</c>,
        /// legacy <c>mm:ss:fff</c> (3-digit ms after second colon), or raw seconds (<c>28.5</c>).
        /// </summary>
        public static bool TryParseTimeToMs(string text, out double milliseconds)
        {
            milliseconds = 0.0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string trimmed = text.Trim();
            if (trimmed.IndexOf(':') < 0)
            {
                if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double rawSec) &&
                    !double.IsNaN(rawSec) && !double.IsInfinity(rawSec) && rawSec >= 0.0)
                {
                    double msVal = rawSec * 1000.0;
                    if (double.IsNaN(msVal) || double.IsInfinity(msVal))
                    {
                        return false;
                    }
                    milliseconds = msVal;
                    return true;
                }
                return false;
            }

            string[] parts = trimmed.Split(':');
            if (parts.Length == 2)
            {
                if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int min) &&
                    min >= 0 &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec) &&
                    !double.IsNaN(sec) && !double.IsInfinity(sec) && sec >= 0.0)
                {
                    double msVal = (min * 60.0 + sec) * 1000.0;
                    if (double.IsNaN(msVal) || double.IsInfinity(msVal))
                    {
                        return false;
                    }
                    milliseconds = msVal;
                    return true;
                }
                return false;
            }

            if (parts.Length == 3)
            {
                if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int p0) || p0 < 0 ||
                    !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int p1) || p1 < 0)
                {
                    return false;
                }

                // Treat 3-digit final segment without decimal point (e.g. "00:02:302") as mm:ss:fff.
                if (parts[2].IndexOf('.') < 0 && parts[2].Length == 3 &&
                    int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int msPart) &&
                    msPart >= 0)
                {
                    double msVal = (p0 * 60.0 + p1) * 1000.0 + msPart;
                    if (double.IsNaN(msVal) || double.IsInfinity(msVal))
                    {
                        return false;
                    }
                    milliseconds = msVal;
                    return true;
                }

                if (double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double secPart) &&
                    !double.IsNaN(secPart) && !double.IsInfinity(secPart) && secPart >= 0.0)
                {
                    double msVal = (p0 * 3600.0 + p1 * 60.0 + secPart) * 1000.0;
                    if (double.IsNaN(msVal) || double.IsInfinity(msVal))
                    {
                        return false;
                    }
                    milliseconds = msVal;
                    return true;
                }
            }

            return false;
        }

        private static Label CreateFieldLabel(string text)
        {
            return new Label
            {
                Text = text,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = StudioDesignSystem.BodyFont(8.5f, FontStyle.Bold),
                ForeColor = StudioDesignSystem.Muted,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 2, 8, 2)
            };
        }

        private static TextBox CreateMonoInputBox()
        {
            return new TextBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = StudioDesignSystem.Void,
                ForeColor = StudioDesignSystem.Frost,
                Font = StudioDesignSystem.UtilityFont(10.5f),
                Margin = Padding.Empty
            };
        }

        private static Panel WrapInput(TextBox box)
        {
            var container = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = StudioDesignSystem.Void,
                Padding = new Padding(8, 5, 8, 4),
                Margin = new Padding(0, 3, 0, 3)
            };
            bool focused = false;
            box.Enter += (s, e) => { focused = true; container.Invalidate(); };
            box.Leave += (s, e) => { focused = false; container.Invalidate(); };
            container.Paint += (s, e) =>
            {
                Color border = focused ? StudioDesignSystem.PulseCyan : StudioDesignSystem.Border;
                using (var pen = new Pen(border, 1f))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, container.Width - 1, container.Height - 1);
                }
            };
            container.Controls.Add(box);
            return container;
        }

        private static Button CreateActionButton(string text, bool primary)
        {
            Button btn = StudioDesignSystem.CreateDeckButton(text);
            btn.AutoSize = false;
            btn.Size = new Size(84, 30);
            btn.Margin = new Padding(8, 0, 0, 0);
            btn.Font = StudioDesignSystem.BodyFont(8.75f, FontStyle.Bold);
            if (primary)
            {
                btn.BackColor = StudioDesignSystem.Lift;
                btn.ForeColor = StudioDesignSystem.PulseCyan;
                btn.FlatAppearance.BorderColor = StudioDesignSystem.PulseCyan;
                btn.FlatAppearance.MouseOverBackColor = StudioDesignSystem.Hover;
            }
            return btn;
        }
    }
}
