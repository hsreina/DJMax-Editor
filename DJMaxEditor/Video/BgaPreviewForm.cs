using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using DJMaxEditor.DJMax;
using DJMaxEditor.Editor;
using DJMaxEditor.UI;
using WeifenLuo.WinFormsUI.Docking;

namespace DJMaxEditor.Video
{
    /// <summary>
    /// Dockable BGA video preview. Synchronises frames to the chart playhead via
    /// <see cref="BgaClockMap"/> rather than the player's wall-clock accumulator.
    /// </summary>
    public sealed class BgaPreviewForm : ToolWindow
    {
        private readonly BgaPreviewControl _preview;
        private readonly Label _title;
        private readonly Label _status;
        private readonly Button _loadButton;
        private readonly Button _clearButton;
        private bool _hasLoadedVideo;
        private readonly System.Windows.Forms.Timer _syncTimer;
        private readonly BgaClockMap _clock = new BgaClockMap();
        private readonly Font _titleFont;
        private readonly Font _utilityFont;

        private EditorDocumentContext _document;
        private Func<int> _playheadVirtualTick;
        private string _bgaPath;
        private int _attachGeneration;
        private CancellationTokenSource _attachCts;
        private readonly Stopwatch _syncClock = Stopwatch.StartNew();
        private long _lastPlaybackPushMs = -1000;
        private int _lastSyncedVirtualTick = int.MinValue;

        public BgaPreviewForm()
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = StudioDesignSystem.Void;
            ClientSize = new Size(420, 320);
            MinimumSize = new Size(240, 180);
            ShowHint = DockState.DockRight;
            TabText = StudioLocale.T("BGA Preview", "BGA 预览");
            Text = TabText;

            _titleFont = StudioDesignSystem.DisplayFont(10f);
            _utilityFont = StudioDesignSystem.BodyFont(8.5f);

            var header = new Panel
            {
                BackColor = StudioDesignSystem.Deck,
                Dock = DockStyle.Top,
                Height = 56,
                Padding = new Padding(10, 8, 10, 8)
            };

            _title = new Label
            {
                AutoSize = true,
                Font = _titleFont,
                ForeColor = StudioDesignSystem.Frost,
                Location = new Point(10, 6),
                Text = StudioLocale.T("BGA", "BGA 视频")
            };

            _status = new Label
            {
                AutoEllipsis = true,
                Font = _utilityFont,
                ForeColor = StudioDesignSystem.Muted,
                Location = new Point(10, 28),
                Size = new Size(280, 20),
                Text = StudioLocale.T("NO VIDEO LOADED", "未加载视频")
            };

            _loadButton = new Button
            {
                FlatStyle = FlatStyle.Flat,
                Font = _utilityFont,
                ForeColor = StudioDesignSystem.Frost,
                Location = new Point(300, 10),
                Size = new Size(52, 24),
                Text = StudioLocale.T("Load", "加载"),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _loadButton.FlatAppearance.BorderColor = StudioDesignSystem.Border;
            _loadButton.Click += OnLoadClicked;

            _clearButton = new Button
            {
                FlatStyle = FlatStyle.Flat,
                Font = _utilityFont,
                ForeColor = StudioDesignSystem.Frost,
                Location = new Point(356, 10),
                Size = new Size(52, 24),
                Text = StudioLocale.T("Clear", "清除"),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _clearButton.FlatAppearance.BorderColor = StudioDesignSystem.Border;
            _clearButton.Click += delegate { ResetAttachment(); };

            header.Controls.Add(_title);
            header.Controls.Add(_status);
            header.Controls.Add(_loadButton);
            header.Controls.Add(_clearButton);
            StudioLocale.LanguageChanged += OnLanguageChanged;
            header.Resize += delegate
            {
                _status.Width = Math.Max(80, header.ClientSize.Width - 140);
                _clearButton.Left = header.ClientSize.Width - _clearButton.Width - 10;
                _loadButton.Left = _clearButton.Left - _loadButton.Width - 4;
            };

            _preview = new BgaPreviewControl();
            Controls.Add(_preview);
            Controls.Add(header);

            _syncTimer = new System.Windows.Forms.Timer { Interval = 33 };
            _syncTimer.Tick += OnSyncTick;
            VisibleChanged += delegate
            {
                if (IsDisposed)
                {
                    return;
                }
                if (Visible)
                {
                    _syncTimer.Start();
                    SyncNow();
                }
                else
                {
                    _syncTimer.Stop();
                }
            };
        }

        /// <summary>
        /// Binds the active document and a playhead provider (typically the editor surface).
        /// </summary>
        public void Bind(EditorDocumentContext document, Func<int> playheadVirtualTick)
        {
            if (IsDisposed)
            {
                return;
            }

            UnbindDocumentEvents();
            _document = document;
            _playheadVirtualTick = playheadVirtualTick;
            _lastSyncedVirtualTick = int.MinValue;

            ResetAttachment();

            if (document == null || document.Model == null)
            {
                _clock.Clear();
                return;
            }

            SubscribeDocumentEvents(document);
            ReloadClockFromDocument();

            string discovered = BgaAttachmentHelper.DiscoverBgaPath(document);
            if (!string.IsNullOrEmpty(discovered))
            {
                _bgaPath = discovered;
                _ = AttachAsync(_bgaPath);
            }
        }

        private void SubscribeDocumentEvents(EditorDocumentContext document)
        {
            if (document?.Model?.Tracks != null)
            {
                document.Model.Tracks.EventAdded += OnDocumentChartMutated;
                document.Model.Tracks.EventRemoved += OnDocumentChartMutated;
            }
            if (document?.UndoManager != null)
            {
                document.UndoManager.OnUndoRedo += OnDocumentUndoRedo;
            }
        }

        private void UnbindDocumentEvents()
        {
            if (_document?.Model?.Tracks != null)
            {
                _document.Model.Tracks.EventAdded -= OnDocumentChartMutated;
                _document.Model.Tracks.EventRemoved -= OnDocumentChartMutated;
            }
            if (_document?.UndoManager != null)
            {
                _document.UndoManager.OnUndoRedo -= OnDocumentUndoRedo;
            }
        }

        private void OnDocumentChartMutated(object sender, EventArgs e)
        {
            ReloadClockAndResync();
        }

        private void OnDocumentUndoRedo(object sender, UndoManager.Action action)
        {
            ReloadClockAndResync();
        }

        private void ReloadClockFromDocument()
        {
            PlayerData model = _document?.Model;
            if (model == null)
            {
                _clock.Clear();
                return;
            }

            _clock.Load(model);
            _clock.Offset = BgaAttachmentHelper.ResolveBgaOffset(model, _clock);
        }

        private void ReloadClockAndResync()
        {
            if (IsDisposed)
            {
                return;
            }
            ReloadClockFromDocument();
            _lastSyncedVirtualTick = int.MinValue;
            SyncNow();
        }

        public void SyncNow()
        {
            if (!Visible || IsDisposed || _preview.Source == null || !_preview.Source.IsOpen)
            {
                return;
            }

            int virtualTick = ReadPlayhead();
            _lastSyncedVirtualTick = virtualTick;
            _preview.Seek(_clock.TimeForVirtualTick(virtualTick));
        }

        public void RefreshPlayback()
        {
            if (!Visible || IsDisposed)
            {
                return;
            }

            _lastPlaybackPushMs = _syncClock.ElapsedMilliseconds;
            int virtualTick = ReadPlayhead();
            if (virtualTick == _lastSyncedVirtualTick)
            {
                return;
            }
            _lastSyncedVirtualTick = virtualTick;
            if (_preview.Source != null && _preview.Source.IsOpen)
            {
                _preview.SeekAsync(_clock.TimeForVirtualTick(virtualTick));
            }
        }

        private void OnSyncTick(object sender, EventArgs e)
        {
            if (!Visible || IsDisposed)
            {
                return;
            }

            // Skip timer polling while the playback render pump is already driving BGA sync.
            if (_syncClock.ElapsedMilliseconds - _lastPlaybackPushMs < 40)
            {
                return;
            }

            int virtualTick = ReadPlayhead();
            if (virtualTick == _lastSyncedVirtualTick)
            {
                return;
            }
            _lastSyncedVirtualTick = virtualTick;

            if (_preview.Source != null && _preview.Source.IsOpen)
            {
                _preview.SeekAsync(_clock.TimeForVirtualTick(virtualTick));
            }
        }

        private int ReadPlayhead()
        {
            if (_playheadVirtualTick != null)
            {
                try
                {
                    return _playheadVirtualTick();
                }
                catch (Exception)
                {
                }
            }

            if (_document != null && _document.Model != null)
            {
                return _document.Model.VirtualCurrentTick;
            }

            return 0;
        }

        private void OnLoadClicked(object sender, EventArgs e)
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Filter = StudioLocale.T(
                    "Video|*.mp4;*.wmv;*.avi;*.mkv;*.mov;*.bik|" +
                    "Technika preview (Bink)|*.bik;*.bik2;*.bk2|" +
                    "All files|*.*",
                    "视频文件|*.mp4;*.wmv;*.avi;*.mkv;*.mov;*.bik|" +
                    "Technika 预览视频 (Bink)|*.bik;*.bik2;*.bk2|" +
                    "所有文件|*.*");
                dialog.Title = StudioLocale.T("Load BGA video", "加载 BGA 视频");
                if (!string.IsNullOrEmpty(_bgaPath))
                {
                    try
                    {
                        dialog.InitialDirectory = Path.GetDirectoryName(_bgaPath);
                    }
                    catch (Exception)
                    {
                    }
                }
                else if (_document != null && !string.IsNullOrEmpty(_document.SourcePath))
                {
                    try
                    {
                        dialog.InitialDirectory = Path.GetDirectoryName(_document.SourcePath);
                    }
                    catch (Exception)
                    {
                    }
                }

                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                _bgaPath = dialog.FileName;
                _ = AttachAsync(_bgaPath);
            }
        }

        private void CancelPendingAttach()
        {
            _attachGeneration++;
            if (_attachCts != null)
            {
                try { _attachCts.Cancel(); } catch { }
                _attachCts.Dispose();
                _attachCts = null;
            }
        }

        private void ResetAttachment()
        {
            CancelPendingAttach();
            _bgaPath = null;
            _hasLoadedVideo = false;
            _preview.Clear();
            if (!IsDisposed)
            {
                _status.Text = StudioLocale.T("NO VIDEO LOADED", "未加载视频");
                _status.ForeColor = StudioDesignSystem.Muted;
            }
        }

        private async Task AttachAsync(string path)
        {
            if (IsDisposed || string.IsNullOrEmpty(path))
            {
                return;
            }

            CancelPendingAttach();
            int generation = _attachGeneration;
            var cts = new CancellationTokenSource();
            _attachCts = cts;
            CancellationToken token = cts.Token;

            string playable = path;
            bool converted = false;

            if (BgaSourceResolver.RequiresTranscode(path))
            {
                _status.Text = StudioLocale.T(
                    "Converting " + Path.GetFileName(path) + "...",
                    "正在转码 " + Path.GetFileName(path) + "...");
                _status.ForeColor = StudioDesignSystem.Muted;

                string resolved = null;
                string failure = null;
                Stopwatch clock = Stopwatch.StartNew();
                await Task.Run(() =>
                {
                    if (!BgaSourceResolver.TryResolve(path, out resolved, out failure, token))
                    {
                        resolved = null;
                    }
                }).ConfigureAwait(true);

                if (IsDisposed || generation != _attachGeneration)
                {
                    return;
                }

                if (resolved == null)
                {
                    _status.Text = failure ?? StudioLocale.T("conversion failed", "转码失败");
                    _status.ForeColor = Color.Salmon;
                    Logs.Write("BGA: transcode failed: {0} for {1}", failure, path);
                    return;
                }

                converted = !string.Equals(resolved, path, StringComparison.OrdinalIgnoreCase);
                Logs.Write(
                    "BGA: transcoded {0} -> {1} in {2}ms",
                    Path.GetFileName(path), resolved, clock.ElapsedMilliseconds);
                playable = resolved;
            }

            if (IsDisposed || generation != _attachGeneration)
            {
                return;
            }

            string error;
            if (!_preview.TryOpen(playable, out error))
            {
                _status.Text = error;
                _status.ForeColor = Color.Salmon;
                Logs.Write("BGA: open failed: {0} for {1}", error, playable);
                return;
            }

            _hasLoadedVideo = true;
            _status.Text = converted
                ? _preview.StatusText + StudioLocale.T(" - converted", " - 已转码")
                : _preview.StatusText;
            _status.ForeColor = StudioDesignSystem.Frost;
            SyncNow();
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => OnLanguageChanged(sender, e))); }
                catch (ObjectDisposedException) { }
                return;
            }
            TabText = StudioLocale.T("BGA Preview", "BGA 预览");
            Text = TabText;
            _title.Text = StudioLocale.T("BGA", "BGA 视频");
            _loadButton.Text = StudioLocale.T("Load", "加载");
            _clearButton.Text = StudioLocale.T("Clear", "清除");
            if (!_hasLoadedVideo && string.IsNullOrEmpty(_bgaPath))
            {
                _status.Text = StudioLocale.T("NO VIDEO LOADED", "未加载视频");
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StudioLocale.LanguageChanged -= OnLanguageChanged;
                CancelPendingAttach();
                UnbindDocumentEvents();
                _syncTimer.Stop();
                _syncTimer.Dispose();
                _titleFont.Dispose();
                _utilityFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
