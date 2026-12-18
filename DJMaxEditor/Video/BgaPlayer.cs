using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace DJMaxEditor.Video
{
    /// <summary>
    /// Non-UI BGA decoder session: open a file, seek by chart time (synchronously while scrubbing
    /// or asynchronously via a triple-buffered pure-CPU pre-scaling worker thread during 240Hz
    /// playback), and expose a reusable opaque <see cref="PixelFormat.Format32bppPArgb"/> Bitmap.
    /// The background worker writes directly to pinned <c>int[]</c> memory with zero GDI+ calls
    /// per frame so it never contends with the UI thread's GDI+ global lock.
    /// </summary>
    public sealed class BgaPlayer : IDisposable
    {
        private readonly object _sourceLock = new object();
        private readonly object _handoffLock = new object();
        private readonly BgaFrameBuffer _frame = new BgaFrameBuffer();

        private IBgaSource _source;
        private bool _ownsSource;
        private string _error;
        private bool _disposed;

        // UI-owned front display slot (never touched by worker thread).
        private PArgbSlot _displaySlot;
        private TimeSpan _onScreen = TimeSpan.MinValue;
        private TimeSpan _onScreenCoverStart = TimeSpan.MinValue;
        private int _displayVersion;
        private int _displayMaxW;
        private int _displayMaxH;

        // Handoff slot guarded strictly by _handoffLock (20 ns swaps, zero decode work).
        private PArgbSlot _readySlot;
        private TimeSpan _readyTimestamp = TimeSpan.MinValue;
        private TimeSpan _readyCoverStart = TimeSpan.MinValue;
        private bool _hasReadyFrame;
        private bool _readyIsBlank;
        private int _readyMaxW;
        private int _readyMaxH;

        // Worker-owned scratch slot (never touched by UI thread while decoding).
        private PArgbSlot _workerSlot;
        private TimeSpan _workerLastTimestamp = TimeSpan.MinValue;
        private TimeSpan _workerCoverStart = TimeSpan.MinValue;
        private int _workerLastMaxW;
        private int _workerLastMaxH;
        private int[] _xTap0 = Array.Empty<int>();
        private int[] _xTap1 = Array.Empty<int>();

        // Coalesced async seek request state (guarded by _handoffLock).
        private int _sourceGeneration;
        private int _workerStateStale;
        private bool _hasPendingRequest;
        private TimeSpan _pendingPosition;
        private int _pendingMaxW;
        private int _pendingMaxH;
        private int _pendingGeneration;
        private bool _stopWorker;
        private AutoResetEvent _workerSignal;
        private Thread _workerThread;

        /// <summary>
        /// Fired on the background decode worker when a newer async frame lands in the ready slot.
        /// Subscribers should marshal UI invalidation onto the UI thread.
        /// </summary>
        public event Action AsyncFrameReady;

        public IBgaSource Source
        {
            get { return _source; }
            set
            {
                if (_disposed || ReferenceEquals(_source, value))
                {
                    return;
                }
                InvalidateAsyncState();
                lock (_sourceLock)
                {
                    if (_source != null && _ownsSource)
                    {
                        _source.Dispose();
                    }
                    _source = value;
                    _ownsSource = false;
                    ResetWorkerDecodeStateLocked();
                }
                Forget();
            }
        }

        public bool IsOpen
        {
            get
            {
                IBgaSource src = _source;
                return !_disposed && src != null && src.IsOpen;
            }
        }

        /// <summary>The UI-owned frame currently decoded (32bppPArgb), or null when nothing is on screen.</summary>
        public Bitmap CurrentBitmap
        {
            get { return _displaySlot?.Bitmap; }
        }

        /// <summary>Monotonic version incremented whenever <see cref="CurrentBitmap"/> content changes.</summary>
        public int CurrentFrameVersion
        {
            get { return _displayVersion; }
        }

        public string StatusText
        {
            get
            {
                if (!string.IsNullOrEmpty(_error))
                {
                    return _error;
                }

                IBgaSource source = _source;
                if (source == null || !source.IsOpen)
                {
                    return string.Empty;
                }

                string text = source.PixelWidth.ToString(CultureInfo.InvariantCulture) + "x" +
                    source.PixelHeight.ToString(CultureInfo.InvariantCulture);

                if (!string.IsNullOrEmpty(source.Description))
                {
                    text = source.Description + " - " + text;
                }

                if (source.FrameRate > 0.0)
                {
                    text += " - " + source.FrameRate.ToString("0.##", CultureInfo.InvariantCulture) + " fps";
                }

                string duration = FormatDuration(source.Duration);
                if (duration != null)
                {
                    text += " - " + duration;
                }

                return text;
            }
        }

        public bool TryOpen(string path, out string error)
        {
            if (_disposed)
            {
                error = "BGA player has been disposed.";
                return false;
            }

            InvalidateAsyncState();
            Forget();

            lock (_sourceLock)
            {
                if (_source == null)
                {
                    _source = new MediaFoundationBgaSource();
                    _ownsSource = true;
                }

                if (!_source.Open(path, out error))
                {
                    _error = error;
                    return false;
                }

                _frame.Resize(_source.PixelWidth, _source.PixelHeight);
                ResetWorkerDecodeStateLocked();
            }

            return true;
        }

        public void Seek(TimeSpan position)
        {
            SeekChanged(position, 0, 0);
        }

        public void Seek(TimeSpan position, int maxWidth, int maxHeight)
        {
            SeekChanged(position, maxWidth, maxHeight);
        }

        public bool SeekChanged(TimeSpan position)
        {
            return SeekChanged(position, 0, 0);
        }

        public bool SeekChanged(TimeSpan position, int maxWidth, int maxHeight)
        {
            if (_disposed)
            {
                return false;
            }

            ConsumePendingFrame();

            IBgaSource source = _source;
            if (source == null || !source.IsOpen)
            {
                return false;
            }

            if (position < TimeSpan.Zero)
            {
                bool hadFrame = _displaySlot != null || _onScreen != TimeSpan.MinValue;
                BlankDisplayFrame();
                return hadFrame;
            }

            bool sameBounds = MatchesOutputCap(maxWidth, maxHeight, _displayMaxW, _displayMaxH, source);
            if (sameBounds && CurrentFrameStillCovers(position, _onScreen, _onScreenCoverStart, _displaySlot != null, source))
            {
                return false;
            }

            lock (_sourceLock)
            {
                source = _source;
                if (_disposed || source == null || !source.IsOpen)
                {
                    return false;
                }

                if (!source.TryGetFrame(position, _frame) || !_frame.HasFrame)
                {
                    return false;
                }

                bool sameTimestamp = _frame.Timestamp == _onScreen;
                if (sameTimestamp && sameBounds && _displaySlot != null)
                {
                    if (position < _onScreenCoverStart || _onScreenCoverStart == TimeSpan.MinValue)
                    {
                        _onScreenCoverStart = position < _frame.Timestamp ? position : _frame.Timestamp;
                    }
                    return false;
                }

                ComputeScaledSize(_frame.Width, _frame.Height, maxWidth, maxHeight, out int outW, out int outH);
                EnsureSlotSize(ref _displaySlot, outW, outH);
                WriteFrameToSlotCpu(_frame, _displaySlot);

                _onScreen = _frame.Timestamp;
                _onScreenCoverStart = position < _frame.Timestamp ? position : _frame.Timestamp;
                _displayMaxW = maxWidth;
                _displayMaxH = maxHeight;
                _displayVersion++;

                _workerLastTimestamp = _frame.Timestamp;
                _workerCoverStart = _onScreenCoverStart;
                _workerLastMaxW = maxWidth;
                _workerLastMaxH = maxHeight;

                lock (_handoffLock)
                {
                    _hasPendingRequest = false;
                    _hasReadyFrame = false;
                    _readyIsBlank = false;
                }
                return true;
            }
        }

        /// <summary>
        /// Non-blocking playback seek: adopts any decoded frame already completed by the worker
        /// thread and queues a coalesced background decode only when the current frame no longer
        /// covers <paramref name="position"/>. Never blocks the UI thread on Media Foundation.
        /// </summary>
        public bool RequestSeekAsync(TimeSpan position, int maxWidth = 0, int maxHeight = 0)
        {
            if (_disposed)
            {
                return false;
            }

            bool adopted = ConsumePendingFrame();

            IBgaSource source = _source;
            if (source == null || !source.IsOpen)
            {
                return adopted;
            }

            if (position < TimeSpan.Zero)
            {
                bool hadFrame = _displaySlot != null || _onScreen != TimeSpan.MinValue;
                if (hadFrame)
                {
                    BlankDisplayFrame();
                }
                lock (_handoffLock)
                {
                    _hasPendingRequest = false;
                }
                return adopted || hadFrame;
            }

            bool sameBounds = MatchesOutputCap(maxWidth, maxHeight, _displayMaxW, _displayMaxH, source);
            if (sameBounds && CurrentFrameStillCovers(position, _onScreen, _onScreenCoverStart, _displaySlot != null, source))
            {
                return adopted;
            }

            EnsureWorkerStarted();

            lock (_handoffLock)
            {
                if (_disposed)
                {
                    return adopted;
                }
                _pendingPosition = position;
                _pendingMaxW = maxWidth;
                _pendingMaxH = maxHeight;
                _pendingGeneration = _sourceGeneration;
                _hasPendingRequest = true;
                if (_workerSignal != null)
                {
                    try { _workerSignal.Set(); } catch (ObjectDisposedException) { }
                }
            }

            return adopted;
        }

        /// <summary>
        /// Swaps the latest worker-decoded bitmap slot into the UI-owned <see cref="CurrentBitmap"/>
        /// slot (triple-buffer handoff, ~20 ns, zero allocation). Returns true if the displayed
        /// frame changed.
        /// </summary>
        public bool ConsumePendingFrame()
        {
            if (_disposed)
            {
                return false;
            }

            bool changed = false;
            lock (_handoffLock)
            {
                if (!_hasReadyFrame)
                {
                    return false;
                }
                _hasReadyFrame = false;

                if (_readyIsBlank)
                {
                    _readyIsBlank = false;
                    _displaySlot?.Dispose();
                    _displaySlot = null;
                    _onScreen = TimeSpan.MinValue;
                    _onScreenCoverStart = TimeSpan.MinValue;
                    _displayMaxW = 0;
                    _displayMaxH = 0;
                    _displayVersion++;
                    return true;
                }

                if (_readySlot != null)
                {
                    PArgbSlot oldDisplay = _displaySlot;
                    _displaySlot = _readySlot;
                    _readySlot = oldDisplay;
                    _onScreen = _readyTimestamp;
                    _onScreenCoverStart = _readyCoverStart;
                    _displayMaxW = _readyMaxW;
                    _displayMaxH = _readyMaxH;
                    _displayVersion++;
                    changed = true;
                }
            }
            return changed;
        }

        public void Clear()
        {
            InvalidateAsyncState();
            lock (_sourceLock)
            {
                if (_source != null)
                {
                    _source.Close();
                }
                ResetWorkerDecodeStateLocked();
                DisposeWorkerResourcesLocked();
            }
            Forget();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            Thread worker;
            AutoResetEvent signal;
            lock (_handoffLock)
            {
                _stopWorker = true;
                _hasPendingRequest = false;
                _sourceGeneration++;
                worker = _workerThread;
                signal = _workerSignal;
            }

            if (signal != null)
            {
                try { signal.Set(); } catch (ObjectDisposedException) { }
            }

            bool workerExited = true;
            if (worker != null && worker.IsAlive && worker != Thread.CurrentThread)
            {
                workerExited = worker.Join(1500);
            }

            bool sourceLockTaken = false;
            try
            {
                Monitor.TryEnter(_sourceLock, workerExited ? Timeout.Infinite : 500, ref sourceLockTaken);
                if (sourceLockTaken)
                {
                    DisposeSourceAndWorkerResourcesLocked();
                }
            }
            finally
            {
                if (sourceLockTaken)
                {
                    Monitor.Exit(_sourceLock);
                }
            }

            lock (_handoffLock)
            {
                _readySlot?.Dispose();
                _readySlot = null;
                _displaySlot?.Dispose();
                _displaySlot = null;
                if (workerExited && _workerSignal != null)
                {
                    _workerSignal.Dispose();
                    _workerSignal = null;
                }
                _workerThread = null;
            }
        }

        private void DisposeSourceAndWorkerResourcesLocked()
        {
            if (_source != null)
            {
                try { _source.Close(); } catch { }
                if (_ownsSource)
                {
                    try { _source.Dispose(); } catch { }
                }
                _source = null;
                _ownsSource = false;
            }
            DisposeWorkerResourcesLocked();
        }

        private void EnsureWorkerStarted()
        {
            if (_workerThread != null)
            {
                return;
            }
            lock (_handoffLock)
            {
                if (_disposed || _workerThread != null)
                {
                    return;
                }
                _workerSignal = new AutoResetEvent(false);
                _workerThread = new Thread(WorkerLoop)
                {
                    IsBackground = true,
                    Name = "BgaDecodeWorker"
                };
                _workerThread.Start();
            }
        }

        private void WorkerLoop()
        {
            try
            {
                while (true)
                {
                    AutoResetEvent signal;
                    lock (_handoffLock)
                    {
                        if (_stopWorker || _disposed)
                        {
                            return;
                        }
                        signal = _workerSignal;
                    }
                    if (signal == null)
                    {
                        return;
                    }

                    try
                    {
                        signal.WaitOne();
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }

                    while (true)
                    {
                        TimeSpan targetPos;
                        int maxW;
                        int maxH;
                        int gen;

                        lock (_handoffLock)
                        {
                            if (_stopWorker || _disposed)
                            {
                                return;
                            }
                            if (!_hasPendingRequest)
                            {
                                break;
                            }
                            targetPos = _pendingPosition;
                            maxW = _pendingMaxW;
                            maxH = _pendingMaxH;
                            gen = _pendingGeneration;
                            _hasPendingRequest = false;
                        }

                        try
                        {
                            DecodeOnWorker(targetPos, maxW, maxH, gen);
                        }
                        catch (Exception ex)
                        {
                            Diagnostics.DiagnosticLog.Exception("bga.worker.decode", ex);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Diagnostics.DiagnosticLog.Exception("bga.worker.loop", ex);
            }
            finally
            {
                if (_disposed)
                {
                    lock (_sourceLock)
                    {
                        DisposeSourceAndWorkerResourcesLocked();
                    }
                    lock (_handoffLock)
                    {
                        if (_workerSignal != null)
                        {
                            try { _workerSignal.Dispose(); } catch { }
                            _workerSignal = null;
                        }
                    }
                }
            }
        }

        private void DecodeOnWorker(TimeSpan position, int maxW, int maxH, int generation)
        {
            if (position < TimeSpan.Zero)
            {
                bool published = false;
                lock (_handoffLock)
                {
                    if (!_disposed && generation == _sourceGeneration && !_readyIsBlank)
                    {
                        _readyIsBlank = true;
                        _readyTimestamp = TimeSpan.MinValue;
                        _readyCoverStart = TimeSpan.MinValue;
                        _hasReadyFrame = true;
                        published = true;
                    }
                }
                if (published)
                {
                    AsyncFrameReady?.Invoke();
                }
                return;
            }

            bool framePublished = false;
            lock (_sourceLock)
            {
                IBgaSource source = _source;
                if (_disposed || source == null || !source.IsOpen || generation != Volatile.Read(ref _sourceGeneration))
                {
                    return;
                }

                if (Interlocked.Exchange(ref _workerStateStale, 0) != 0)
                {
                    _workerLastTimestamp = TimeSpan.MinValue;
                    _workerCoverStart = TimeSpan.MinValue;
                    _workerLastMaxW = 0;
                    _workerLastMaxH = 0;
                }

                bool sameBounds = MatchesOutputCap(maxW, maxH, _workerLastMaxW, _workerLastMaxH, source);
                if (sameBounds && CurrentFrameStillCovers(position, _workerLastTimestamp, _workerCoverStart, _workerLastTimestamp != TimeSpan.MinValue, source))
                {
                    return;
                }

                if (!source.TryGetFrame(position, _frame) || !_frame.HasFrame)
                {
                    return;
                }

                if (generation != Volatile.Read(ref _sourceGeneration))
                {
                    return;
                }

                if (_frame.Timestamp == _workerLastTimestamp && sameBounds)
                {
                    if (position < _workerCoverStart || _workerCoverStart == TimeSpan.MinValue)
                    {
                        _workerCoverStart = position < _frame.Timestamp ? position : _frame.Timestamp;
                    }
                    return;
                }

                ComputeScaledSize(_frame.Width, _frame.Height, maxW, maxH, out int outW, out int outH);
                EnsureSlotSize(ref _workerSlot, outW, outH);
                WriteFrameToSlotCpu(_frame, _workerSlot);

                TimeSpan coverStart = position < _frame.Timestamp ? position : _frame.Timestamp;
                _workerLastTimestamp = _frame.Timestamp;
                _workerCoverStart = coverStart;
                _workerLastMaxW = maxW;
                _workerLastMaxH = maxH;

                lock (_handoffLock)
                {
                    if (!_disposed && generation == _sourceGeneration)
                    {
                        PArgbSlot recycled = _readySlot;
                        _readySlot = _workerSlot;
                        _workerSlot = recycled;
                        _readyTimestamp = _frame.Timestamp;
                        _readyCoverStart = coverStart;
                        _readyIsBlank = false;
                        _readyMaxW = maxW;
                        _readyMaxH = maxH;
                        _hasReadyFrame = true;
                        framePublished = true;
                    }
                }
            }

            if (framePublished)
            {
                AsyncFrameReady?.Invoke();
            }
        }

        private void InvalidateAsyncState()
        {
            lock (_handoffLock)
            {
                _sourceGeneration++;
                _hasPendingRequest = false;
                _readySlot?.Dispose();
                _readySlot = null;
                _readyTimestamp = TimeSpan.MinValue;
                _readyCoverStart = TimeSpan.MinValue;
                _hasReadyFrame = false;
                _readyIsBlank = false;
                _readyMaxW = 0;
                _readyMaxH = 0;
            }
        }

        private void ResetWorkerDecodeStateLocked()
        {
            _workerLastTimestamp = TimeSpan.MinValue;
            _workerCoverStart = TimeSpan.MinValue;
            _workerLastMaxW = 0;
            _workerLastMaxH = 0;
            _frame.Clear();
        }

        private void DisposeWorkerResourcesLocked()
        {
            _workerSlot?.Dispose();
            _workerSlot = null;
            _frame.Clear();
        }

        /// <summary>
        /// Pure-CPU BGRA/BGRX -> opaque 32bppPArgb downscaler (2x2 box average when downscaling,
        /// direct opaque copy when 1:1). Performs ZERO GDI+ calls so the background worker never
        /// contends with the UI thread on Windows' global gdiplus.dll lock.
        /// </summary>
        private void WriteFrameToSlotCpu(BgaFrameBuffer frame, PArgbSlot dst)
        {
            if (frame == null || !frame.HasFrame || frame.Pixels == null || dst == null)
            {
                return;
            }

            byte[] src = frame.Pixels;
            int[] outPx = dst.Pixels;
            int srcW = frame.Width;
            int srcH = frame.Height;
            int srcStride = frame.Stride;
            int dstW = dst.Width;
            int dstH = dst.Height;
            const int opaqueAlpha = unchecked((int)0xFF000000);

            if (srcW == dstW && srcH == dstH)
            {
                for (int y = 0; y < dstH; y++)
                {
                    int sRow = y * srcStride;
                    int dRow = y * dstW;
                    for (int x = 0; x < dstW; x++)
                    {
                        int si = sRow + (x << 2);
                        outPx[dRow + x] = opaqueAlpha | (src[si + 2] << 16) | (src[si + 1] << 8) | src[si];
                    }
                }
                return;
            }

            if (_xTap0.Length < dstW)
            {
                _xTap0 = new int[dstW];
                _xTap1 = new int[dstW];
            }

            // Precompute 2 horizontal sample taps per output column for crisp anti-aliased 2x2 box downscaling.
            int maxSx = srcW - 1;
            int maxSy = srcH - 1;
            for (int x = 0; x < dstW; x++)
            {
                int sx0 = (int)((long)x * srcW / dstW);
                int sx1 = (int)(((long)(x + 1) * srcW - 1) / dstW);
                if (sx0 > maxSx) sx0 = maxSx;
                if (sx1 > maxSx) sx1 = maxSx;
                _xTap0[x] = sx0 << 2;
                _xTap1[x] = sx1 << 2;
            }

            int[] xt0 = _xTap0;
            int[] xt1 = _xTap1;
            for (int y = 0; y < dstH; y++)
            {
                int sy0 = (int)((long)y * srcH / dstH);
                int sy1 = (int)(((long)(y + 1) * srcH - 1) / dstH);
                if (sy0 > maxSy) sy0 = maxSy;
                if (sy1 > maxSy) sy1 = maxSy;
                int row0 = sy0 * srcStride;
                int row1 = sy1 * srcStride;
                int dRow = y * dstW;

                for (int x = 0; x < dstW; x++)
                {
                    int o0 = xt0[x];
                    int o1 = xt1[x];
                    int i00 = row0 + o0;
                    int i01 = row0 + o1;
                    int i10 = row1 + o0;
                    int i11 = row1 + o1;

                    int b = (src[i00] + src[i01] + src[i10] + src[i11] + 2) >> 2;
                    int g = (src[i00 + 1] + src[i01 + 1] + src[i10 + 1] + src[i11 + 1] + 2) >> 2;
                    int r = (src[i00 + 2] + src[i01 + 2] + src[i10 + 2] + src[i11 + 2] + 2) >> 2;
                    outPx[dRow + x] = opaqueAlpha | (r << 16) | (g << 8) | b;
                }
            }
        }

        private static void EnsureSlotSize(ref PArgbSlot slot, int width, int height)
        {
            if (width <= 0 || height <= 0)
            {
                return;
            }
            if (slot != null && slot.Width == width && slot.Height == height)
            {
                return;
            }
            slot?.Dispose();
            slot = new PArgbSlot(width, height);
        }

        private static void ComputeScaledSize(int srcW, int srcH, int maxW, int maxH, out int outW, out int outH)
        {
            outW = Math.Max(1, srcW);
            outH = Math.Max(1, srcH);
            if (maxW <= 0 || maxH <= 0)
            {
                return;
            }
            if (srcW <= maxW && srcH <= maxH)
            {
                return;
            }
            double scale = Math.Min((double)maxW / srcW, (double)maxH / srcH);
            outW = Math.Max(1, (int)Math.Round(srcW * scale));
            outH = Math.Max(1, (int)Math.Round(srcH * scale));
        }

        private static bool MatchesOutputCap(int reqW, int reqH, int curW, int curH, IBgaSource source)
        {
            if (reqW == curW && reqH == curH)
            {
                return true;
            }
            if (source == null || source.PixelWidth <= 0 || source.PixelHeight <= 0)
            {
                return true;
            }
            ComputeScaledSize(source.PixelWidth, source.PixelHeight, reqW, reqH, out int rw, out int rh);
            ComputeScaledSize(source.PixelWidth, source.PixelHeight, curW, curH, out int cw, out int ch);
            return rw == cw && rh == ch;
        }

        private static bool CurrentFrameStillCovers(
            TimeSpan position,
            TimeSpan onScreen,
            TimeSpan coverStart,
            bool hasBitmap,
            IBgaSource source)
        {
            if (!hasBitmap || onScreen == TimeSpan.MinValue || source == null)
            {
                return false;
            }

            TimeSpan minCovered = (coverStart != TimeSpan.MinValue && coverStart < onScreen)
                ? coverStart
                : onScreen;
            if (position < minCovered)
            {
                return false;
            }

            if (source.FrameRate <= 0.0)
            {
                return false;
            }

            double span = TimeSpan.TicksPerSecond / source.FrameRate;
            if (span <= 1.0)
            {
                return false;
            }

            long spanTicks = (long)Math.Round(span);
            long frameEnd = onScreen.Ticks + spanTicks;
            if (position.Ticks < frameEnd)
            {
                return true;
            }

            // Once playback passes the video duration (or holds the final video frame past container
            // duration even when trailing audio/padding leaves a gap), hold the last frame without
            // repeatedly waking the decoder on every 240Hz tick.
            if (source.Duration > TimeSpan.Zero &&
                position.Ticks >= source.Duration.Ticks - spanTicks &&
                (onScreen.Ticks >= source.Duration.Ticks - (spanTicks * 2) ||
                 (coverStart != TimeSpan.MinValue && position.Ticks >= source.Duration.Ticks && onScreen.Ticks >= coverStart.Ticks)))
            {
                return true;
            }

            return false;
        }

        private void Forget()
        {
            BlankDisplayFrame();
            _error = null;
        }

        private void BlankDisplayFrame()
        {
            if (_displaySlot == null && _onScreen == TimeSpan.MinValue)
            {
                return;
            }

            _displaySlot?.Dispose();
            _displaySlot = null;
            _onScreen = TimeSpan.MinValue;
            _onScreenCoverStart = TimeSpan.MinValue;
            _displayMaxW = 0;
            _displayMaxH = 0;
            _displayVersion++;
            Interlocked.Exchange(ref _workerStateStale, 1);
            lock (_handoffLock)
            {
                _hasReadyFrame = false;
                _readyIsBlank = false;
            }
        }

        private static string FormatDuration(TimeSpan duration)
        {
            if (duration <= TimeSpan.Zero)
            {
                return null;
            }

            if (duration.TotalHours >= 1.0)
            {
                return ((int)duration.TotalHours).ToString(CultureInfo.InvariantCulture) + ":" +
                    duration.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" +
                    duration.Seconds.ToString("00", CultureInfo.InvariantCulture);
            }

            return ((int)duration.TotalMinutes).ToString(CultureInfo.InvariantCulture) + ":" +
                duration.Seconds.ToString("00", CultureInfo.InvariantCulture);
        }

        private sealed class PArgbSlot : IDisposable
        {
            public readonly int Width;
            public readonly int Height;
            public readonly int[] Pixels;
            private GCHandle _pin;
            public Bitmap Bitmap;

            public PArgbSlot(int width, int height)
            {
                Width = width;
                Height = height;
                int pixelCount = checked(width * height);
                int stride = checked(width * 4);
                Pixels = new int[pixelCount];
                _pin = GCHandle.Alloc(Pixels, GCHandleType.Pinned);
                try
                {
                    Bitmap = new Bitmap(width, height, stride, PixelFormat.Format32bppPArgb, _pin.AddrOfPinnedObject());
                }
                catch
                {
                    if (_pin.IsAllocated)
                    {
                        _pin.Free();
                    }
                    throw;
                }
            }

            ~PArgbSlot()
            {
                Dispose(false);
            }

            public void Dispose()
            {
                Dispose(true);
                GC.SuppressFinalize(this);
            }

            private void Dispose(bool disposing)
            {
                if (disposing && Bitmap != null)
                {
                    Bitmap.Dispose();
                    Bitmap = null;
                }
                if (_pin.IsAllocated)
                {
                    _pin.Free();
                }
            }
        }
    }
}
