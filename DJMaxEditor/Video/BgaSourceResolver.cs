using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace DJMaxEditor.Video
{
    /// <summary>
    /// Turns files Media Foundation cannot decode (notably Technika Bink previews) into
    /// cached H.264 MP4 via an optional FFmpeg child process.
    /// </summary>
    internal static class BgaSourceResolver
    {
        private static readonly HashSet<string> AlwaysTranscode =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".bik", ".bik2", ".bk2", ".smk" };

        private static readonly string CacheRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DJMaxEditor", "bga-cache");

        private static readonly TimeSpan TranscodeTimeout = TimeSpan.FromMinutes(5);
        private const int MaxSanitisedStemLength = 48;
        private const int MaxStderrChars = 16 * 1024;
        private const long MaxCacheBytes = 512L * 1024L * 1024L;
        private const int MaxCacheFiles = 100;

        private static readonly string[] DiscoveryExtensions =
            { ".mp4", ".bik", ".bik2", ".bk2", ".smk", ".mkv", ".wmv", ".avi", ".mov" };

        private sealed class RefCountedSemaphore
        {
            public readonly SemaphoreSlim Semaphore = new SemaphoreSlim(1, 1);
            public int RefCount;
        }

        private static readonly object FfmpegProbeLock = new object();
        private static readonly object DestinationLocksSync = new object();
        private static readonly Dictionary<string, RefCountedSemaphore> DestinationLocks =
            new Dictionary<string, RefCountedSemaphore>(StringComparer.OrdinalIgnoreCase);

        private static string _ffmpegProbed;
        private static bool _ffmpegProbeDone;
        private static string _ffmpegOverride;

        public static string ExplicitFfmpegPath
        {
            get
            {
                lock (FfmpegProbeLock)
                {
                    return _ffmpegOverride;
                }
            }
            set
            {
                string cleaned = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                lock (FfmpegProbeLock)
                {
                    if (string.Equals(cleaned, _ffmpegOverride, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                    _ffmpegOverride = cleaned;
                    _ffmpegProbeDone = false;
                    _ffmpegProbed = null;
                }
            }
        }

        internal static bool RequiresTranscode(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            try
            {
                return AlwaysTranscode.Contains(Path.GetExtension(path));
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// Looks for a BGA beside a chart. Prefers &lt;folder&gt;_pre / &lt;stem&gt;_pre names,
        /// then a lone video file in the folder.
        /// </summary>
        public static string FindForChart(string chartPath)
        {
            if (string.IsNullOrEmpty(chartPath))
            {
                return null;
            }

            string folder;
            string chartStem;
            string songKey;
            try
            {
                folder = Path.GetDirectoryName(chartPath);
                chartStem = Path.GetFileNameWithoutExtension(chartPath);
                songKey = string.IsNullOrEmpty(folder) ? null : Path.GetFileName(folder);
            }
            catch (ArgumentException)
            {
                return null;
            }

            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                return null;
            }

            var candidateFolders = new List<string>(3) { folder };
            string childVideo = Path.Combine(folder, "video");
            if (Directory.Exists(childVideo))
            {
                candidateFolders.Add(childVideo);
            }
            if (string.Equals(songKey, "charts", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(songKey, "chart", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    DirectoryInfo parent = Directory.GetParent(
                        Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (parent != null && parent.Exists)
                    {
                        songKey = parent.Name;
                        string siblingVideo = Path.Combine(parent.FullName, "video");
                        if (Directory.Exists(siblingVideo))
                        {
                            candidateFolders.Add(siblingVideo);
                        }
                    }
                }
                catch (Exception)
                {
                }
            }

            // BEATCRAFT CYCLON layout: <game>\Data\Pt\<song>_<diff>.xml -> <game>\Movie\InGameHD\<song>.mp4 or Movie\InGame\<song>.mp4
            string cyclonBaseStem = null;
            if (string.Equals(songKey, "pt", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    DirectoryInfo dataDir = Directory.GetParent(
                        Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    DirectoryInfo gameRoot = dataDir != null && dataDir.Exists ? dataDir.Parent : null;
                    if (gameRoot != null && gameRoot.Exists)
                    {
                        string movieHd = Path.Combine(gameRoot.FullName, "Movie", "InGameHD");
                        if (Directory.Exists(movieHd))
                        {
                            candidateFolders.Add(movieHd);
                        }
                        string movieSd = Path.Combine(gameRoot.FullName, "Movie", "InGame");
                        if (Directory.Exists(movieSd))
                        {
                            candidateFolders.Add(movieSd);
                        }
                    }
                    if (!string.IsNullOrEmpty(chartStem))
                    {
                        int lastUnderscore = chartStem.LastIndexOf('_');
                        if (lastUnderscore > 0 && lastUnderscore < chartStem.Length - 1)
                        {
                            cyclonBaseStem = chartStem.Substring(0, lastUnderscore);
                        }
                    }
                }
                catch (Exception)
                {
                }
            }

            List<string> stems = new List<string>(6);
            if (!string.IsNullOrEmpty(cyclonBaseStem))
            {
                stems.Add(cyclonBaseStem);
            }
            if (!string.IsNullOrEmpty(songKey) &&
                !string.Equals(songKey, "pt", StringComparison.OrdinalIgnoreCase))
            {
                stems.Add(songKey + "_pre");
                stems.Add(songKey);
            }
            if (!string.IsNullOrEmpty(chartStem))
            {
                stems.Add(chartStem + "_pre");
                stems.Add(chartStem);
            }
            stems.Add("bga");

            foreach (string searchDir in candidateFolders)
            {
                foreach (string stem in stems)
                {
                    foreach (string extension in DiscoveryExtensions)
                    {
                        string candidate = Path.Combine(searchDir, stem + extension);
                        try
                        {
                            if (File.Exists(candidate))
                            {
                                return candidate;
                            }
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
            }

            foreach (string searchDir in candidateFolders)
            {
                try
                {
                    string lone = null;
                    foreach (string file in Directory.EnumerateFiles(searchDir))
                    {
                        if (!IsVideoDiscoveryFile(file))
                        {
                            continue;
                        }
                        if (lone != null)
                        {
                            lone = null;
                            break;
                        }
                        lone = file;
                    }
                    if (lone != null)
                    {
                        return lone;
                    }
                }
                catch (Exception)
                {
                }
            }

            return null;
        }

        private static bool IsVideoDiscoveryFile(string path)
        {
            string ext;
            try { ext = Path.GetExtension(path); } catch (ArgumentException) { return false; }
            for (int i = 0; i < DiscoveryExtensions.Length; i++)
            {
                if (string.Equals(ext, DiscoveryExtensions[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Returns a path Media Foundation can open. Blocking — call off the UI thread when
        /// a Bink conversion is required.
        /// </summary>
        internal static bool TryResolve(string path, out string playablePath, out string error)
        {
            return TryResolve(path, out playablePath, out error, CancellationToken.None);
        }

        internal static bool TryResolve(
            string path,
            out string playablePath,
            out string error,
            CancellationToken cancellationToken)
        {
            playablePath = path;
            error = null;

            if (!RequiresTranscode(path))
            {
                return true;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                error = "cancelled";
                return false;
            }

            if (!File.Exists(path))
            {
                error = "file not found";
                return false;
            }

            string ffmpeg = FindFfmpeg();
            if (ffmpeg == null)
            {
                error = Path.GetExtension(path).TrimStart('.').ToUpperInvariant() +
                    " video needs FFmpeg, " +
                    (string.IsNullOrEmpty(ExplicitFfmpegPath)
                        ? "which was not found on PATH (place ffmpeg.exe beside the editor or on PATH)"
                        : "and there is no valid ffmpeg.exe at the configured path");
                return false;
            }

            string cached;
            try
            {
                cached = CachePathFor(path);
            }
            catch (Exception ex)
            {
                error = "cache path failed: " + ex.Message;
                return false;
            }

            if (IsValidCacheFile(cached))
            {
                playablePath = cached;
                return true;
            }

            RefCountedSemaphore entry;
            lock (DestinationLocksSync)
            {
                if (!DestinationLocks.TryGetValue(cached, out entry))
                {
                    entry = new RefCountedSemaphore();
                    DestinationLocks[cached] = entry;
                }
                entry.RefCount++;
            }

            bool acquired = false;
            try
            {
                try
                {
                    entry.Semaphore.Wait(cancellationToken);
                    acquired = true;
                }
                catch (OperationCanceledException)
                {
                    error = "cancelled";
                    return false;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    error = "cancelled";
                    return false;
                }

                if (IsValidCacheFile(cached))
                {
                    playablePath = cached;
                    return true;
                }

                return Transcode(ffmpeg, path, cached, cancellationToken, out playablePath, out error);
            }
            finally
            {
                if (acquired)
                {
                    entry.Semaphore.Release();
                }
                bool shouldDispose = false;
                lock (DestinationLocksSync)
                {
                    entry.RefCount--;
                    if (entry.RefCount <= 0)
                    {
                        if (DestinationLocks.TryGetValue(cached, out RefCountedSemaphore current) &&
                            ReferenceEquals(current, entry))
                        {
                            DestinationLocks.Remove(cached);
                        }
                        shouldDispose = true;
                    }
                }
                if (shouldDispose)
                {
                    entry.Semaphore.Dispose();
                }
            }
        }

        private static bool IsValidCacheFile(string path)
        {
            try
            {
                return File.Exists(path) && new FileInfo(path).Length > 0L;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool Transcode(
            string ffmpeg,
            string source,
            string destination,
            CancellationToken cancellationToken,
            out string playablePath,
            out string error)
        {
            playablePath = source;
            error = null;

            string partial = destination + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                string destDir = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                string fullSource = Path.GetFullPath(source);
                string fullPartial = Path.GetFullPath(partial);

                // Prefix input with file: so paths containing colons cannot be interpreted
                // as FFmpeg protocols. Use full Windows CommandLineToArgvW quoting.
                string arguments =
                    "-nostdin -hide_banner -loglevel error -y" +
                    " -i " + Quote("file:" + fullSource) +
                    " -an -c:v libx264 -preset veryfast -crf 20 -pix_fmt yuv420p" +
                    " -movflags +faststart -f mp4 " + Quote(fullPartial);

                var startInfo = new ProcessStartInfo(ffmpeg, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = false,
                    WorkingDirectory = Path.GetDirectoryName(ffmpeg) ?? CacheRoot,
                };

                var stderrBuffer = new StringBuilder(512);
                object stderrLock = new object();

                using (Process process = new Process { StartInfo = startInfo })
                {
                    process.ErrorDataReceived += (sender, args) =>
                    {
                        if (args.Data == null)
                        {
                            return;
                        }
                        lock (stderrLock)
                        {
                            if (stderrBuffer.Length < MaxStderrChars)
                            {
                                stderrBuffer.AppendLine(args.Data);
                            }
                        }
                    };

                    if (!process.Start())
                    {
                        error = "FFmpeg did not start";
                        return false;
                    }

                    process.BeginErrorReadLine();

                    Stopwatch timer = Stopwatch.StartNew();
                    bool exited = false;
                    while (timer.Elapsed < TranscodeTimeout)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            TryKill(process);
                            error = "cancelled";
                            return false;
                        }

                        if (process.WaitForExit(100))
                        {
                            exited = true;
                            break;
                        }
                    }

                    if (!exited)
                    {
                        TryKill(process);
                        error = "FFmpeg timed out after " +
                            TranscodeTimeout.TotalMinutes.ToString(CultureInfo.InvariantCulture) + " minutes";
                        return false;
                    }

                    // Flush remaining async stderr callbacks now that the process has exited.
                    process.WaitForExit();

                    string stderr;
                    lock (stderrLock)
                    {
                        stderr = stderrBuffer.ToString();
                    }

                    if (process.ExitCode != 0)
                    {
                        error = "FFmpeg failed: " + FirstLine(stderr);
                        return false;
                    }
                }

                if (!File.Exists(partial) || new FileInfo(partial).Length == 0L)
                {
                    error = "FFmpeg produced no output";
                    return false;
                }

                if (File.Exists(destination))
                {
                    File.Replace(partial, destination, null);
                }
                else
                {
                    File.Move(partial, destination);
                }

                PruneCacheBestEffort(destination);

                playablePath = destination;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
            finally
            {
                TryDelete(partial);
            }
        }

        internal static string Quote(string arg)
        {
            if (arg == null)
            {
                return "\"\"";
            }

            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\0' || c == '\r' || c == '\n')
                {
                    throw new ArgumentException("FFmpeg argument contains forbidden control characters.");
                }
            }

            if (arg.Length == 0)
            {
                return "\"\"";
            }

            // Windows CommandLineToArgvW escaping: double backslashes before quotes and
            // double trailing backslashes before the closing quote.
            var sb = new StringBuilder(arg.Length + 8);
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0)
            {
                sb.Append('\\', backslashes * 2);
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static string CachePathFor(string path)
        {
            FileInfo info = new FileInfo(path);
            string identity = info.FullName.ToUpperInvariant() + "|" +
                info.Length.ToString(CultureInfo.InvariantCulture) + "|" +
                info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);

            byte[] hash;
            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes(identity));
            }

            StringBuilder name = new StringBuilder(24);
            for (int i = 0; i < 10; i++)
            {
                name.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            }

            string stem = SanitiseStem(Path.GetFileNameWithoutExtension(path));
            string leaf = stem.Length == 0 ? name.ToString() : stem + "-" + name;
            return Path.Combine(CacheRoot, leaf + ".mp4");
        }

        private static string SanitiseStem(string stem)
        {
            if (string.IsNullOrEmpty(stem))
            {
                return string.Empty;
            }

            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder text = new StringBuilder(Math.Min(stem.Length, MaxSanitisedStemLength));
            foreach (char character in stem)
            {
                if (text.Length >= MaxSanitisedStemLength)
                {
                    break;
                }
                text.Append(Array.IndexOf(invalid, character) >= 0 ? '_' : character);
            }

            return text.ToString().Trim().TrimEnd('.');
        }

        private static void PruneCacheBestEffort(string keepPath)
        {
            try
            {
                if (!Directory.Exists(CacheRoot))
                {
                    return;
                }

                var cacheDir = new DirectoryInfo(CacheRoot);
                // Clean up orphaned .part files left behind by interrupted/killed transcodes.
                DateTime staleCutoff = DateTime.UtcNow.AddMinutes(-30);
                foreach (FileInfo partFile in cacheDir.GetFiles("*.part"))
                {
                    if (partFile.LastWriteTimeUtc < staleCutoff)
                    {
                        try { partFile.Delete(); } catch { }
                    }
                }

                var files = cacheDir.GetFiles("*.mp4");
                long totalBytes = 0;
                for (int i = 0; i < files.Length; i++)
                {
                    totalBytes += files[i].Length;
                }

                if (files.Length <= MaxCacheFiles && totalBytes <= MaxCacheBytes)
                {
                    return;
                }

                Array.Sort(files, (a, b) => a.LastAccessTimeUtc.CompareTo(b.LastAccessTimeUtc));
                int remaining = files.Length;
                for (int i = 0; i < files.Length && (remaining > MaxCacheFiles || totalBytes > MaxCacheBytes); i++)
                {
                    if (string.Equals(files[i].FullName, keepPath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    try
                    {
                        long len = files[i].Length;
                        files[i].Delete();
                        totalBytes -= len;
                        remaining--;
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        internal static string FindFfmpeg()
        {
            lock (FfmpegProbeLock)
            {
                if (_ffmpegProbeDone && (_ffmpegProbed != null || !string.IsNullOrEmpty(_ffmpegOverride)))
                {
                    return _ffmpegProbed;
                }

                string probed = ProbeFfmpeg(_ffmpegOverride);
                _ffmpegProbed = probed;
                if (probed != null || !string.IsNullOrEmpty(_ffmpegOverride))
                {
                    _ffmpegProbeDone = true;
                }
                return _ffmpegProbed;
            }
        }

        private static bool IsStrictLocalAbsolutePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length < 3)
            {
                return false;
            }
            return char.IsLetter(path[0]) &&
                path[1] == ':' &&
                (path[2] == Path.DirectorySeparatorChar || path[2] == Path.AltDirectorySeparatorChar);
        }

        private static bool IsValidFfmpegExecutable(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return false;
            }

            try
            {
                if (!IsStrictLocalAbsolutePath(candidate))
                {
                    return false;
                }
                if (!string.Equals(Path.GetExtension(candidate), ".exe", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                return File.Exists(candidate);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string ProbeFfmpeg(string explicitPath)
        {
            if (!string.IsNullOrEmpty(explicitPath))
            {
                string trimmed = explicitPath.Trim().Trim('"');
                return IsValidFfmpegExecutable(trimmed) ? trimmed : null;
            }

            List<string> candidates = new List<string>();

            // Prefer editor's own directory first to avoid PATH / CWD hijacking.
            string ourFolder = Path.GetDirectoryName(typeof(BgaSourceResolver).Assembly.Location);
            if (!string.IsNullOrEmpty(ourFolder))
            {
                candidates.Add(Path.Combine(ourFolder, "ffmpeg.exe"));
            }

            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(programFiles))
            {
                candidates.Add(Path.Combine(programFiles, "ffmpeg", "bin", "ffmpeg.exe"));
            }

            string pathVariable = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathVariable))
            {
                foreach (string rawDirectory in pathVariable.Split(Path.PathSeparator))
                {
                    if (string.IsNullOrWhiteSpace(rawDirectory))
                    {
                        continue;
                    }

                    string directory = rawDirectory.Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(directory))
                    {
                        continue;
                    }

                    try
                    {
                        // Require strict local drive-letter paths (blocks ".", "C:sub", "\sub", and "\\UNC").
                        if (!IsStrictLocalAbsolutePath(directory))
                        {
                            continue;
                        }
                        candidates.Add(Path.Combine(directory, "ffmpeg.exe"));
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            foreach (string candidate in candidates)
            {
                if (IsValidFfmpegExecutable(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return "no diagnostic output";
            }

            string[] lines = text.Split('\n');
            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (trimmed.Length > 0)
                {
                    return trimmed.Length > 200 ? trimmed.Substring(0, 200) : trimmed;
                }
            }

            return "no diagnostic output";
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    process.WaitForExit(2000);
                }
            }
            catch (Exception)
            {
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
