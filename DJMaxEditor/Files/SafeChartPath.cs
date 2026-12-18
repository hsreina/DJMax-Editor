using System;
using System.Collections.Generic;
using System.IO;

namespace DJMaxEditor.Files
{
    /// <summary>
    /// Resolves untrusted relative asset paths from chart files while guaranteeing the
    /// resolved path stays strictly inside approved local asset directories (blocking
    /// path traversal, absolute paths, drive-relative paths, UNC/SMB shares, ADS colons,
    /// and control chars).
    /// </summary>
    internal static class SafeChartPath
    {
        private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();
        private static readonly string[] FallbackAudioExtensions = { ".ogg", ".wav", ".flac", ".mp3" };
        private static readonly string[] AudioSubfolderNames = { "audio", "sounds", "keysounds", "song" };
        private static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        /// <summary>Upper bound for chart files read into memory (64 MB, safe for 32-bit x86).</summary>
        public const int MaxChartFileBytes = 64 * 1024 * 1024;

        /// <summary>
        /// Reads a chart file up to <paramref name="maxBytes"/>, rejecting oversized files
        /// before allocating managed arrays in the 32-bit process.
        /// </summary>
        public static byte[] ReadFileBytesBounded(string path, int maxBytes = MaxChartFileBytes)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("File path is empty.", nameof(path));
            }

            var info = new FileInfo(path);
            if (!info.Exists)
            {
                throw new FileNotFoundException("Chart file not found.", path);
            }
            if (info.Length > maxBytes)
            {
                throw new ChartLoadException(
                    ChartLoadError.InvalidCount,
                    $"File size ({info.Length:N0} bytes) exceeds the {maxBytes / (1024 * 1024)} MB chart safety limit.",
                    0);
            }

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (fs.Length > maxBytes)
                {
                    throw new ChartLoadException(
                        ChartLoadError.InvalidCount,
                        $"File size ({fs.Length:N0} bytes) exceeds the {maxBytes / (1024 * 1024)} MB chart safety limit.",
                        0);
                }

                int expected = (int)fs.Length;
                var ms = new MemoryStream(expected > 0 ? expected : 4096);
                byte[] buffer = new byte[Math.Min(81920, Math.Max(4096, expected))];
                int read;
                while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (ms.Length + read > maxBytes)
                    {
                        throw new ChartLoadException(
                            ChartLoadError.InvalidCount,
                            $"File size exceeds the {maxBytes / (1024 * 1024)} MB chart safety limit.",
                            0);
                    }
                    ms.Write(buffer, 0, read);
                }
                return ms.ToArray();
            }
        }

        private static string NormalizeDirectoryPath(string path)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) &&
                string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            {
                return full;
            }
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>
        /// Builds the ordered list of safe local directories to probe for a chart's
        /// keysound samples: chart folder itself, child audio folders, sibling audio
        /// folders (e.g. DJMax Respect V <c>charts\..\audio\</c>), and sibling
        /// <c>pack_*\audio\</c> folders (e.g. EZ2ON exported chart bundles).
        /// </summary>
        public static IReadOnlyList<string> DiscoverAudioDirectories(string chartDirectory)
        {
            var result = new List<string>(8);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryAddDir(string path)
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                try
                {
                    string full = NormalizeDirectoryPath(path);
                    if (seen.Add(full) && Directory.Exists(full))
                    {
                        result.Add(full);
                    }
                }
                catch (Exception)
                {
                }
            }

            if (string.IsNullOrWhiteSpace(chartDirectory))
            {
                return result;
            }

            // 1. Exact chart folder first (classic BMS / PT / TECH layouts).
            TryAddDir(chartDirectory);

            // 2. Direct child audio folders.
            for (int i = 0; i < AudioSubfolderNames.Length; i++)
            {
                TryAddDir(Path.Combine(chartDirectory, AudioSubfolderNames[i]));
            }

            // 3. Sibling audio folders and pack_*\audio folders when chart sits in a
            //    structured song folder (e.g. songs\<song>\charts\ or <song>\chart\).
            try
            {
                string normalizedChartDir = NormalizeDirectoryPath(chartDirectory);
                DirectoryInfo parent = Directory.GetParent(normalizedChartDir);
                if (parent != null && parent.Exists)
                {
                    for (int i = 0; i < AudioSubfolderNames.Length; i++)
                    {
                        TryAddDir(Path.Combine(parent.FullName, AudioSubfolderNames[i]));
                    }

                    int packCount = 0;
                    foreach (string sub in Directory.EnumerateDirectories(parent.FullName, "pack_*"))
                    {
                        TryAddDir(Path.Combine(sub, "audio"));
                        if (++packCount >= 8) break;
                    }

                    string dirName = Path.GetFileName(normalizedChartDir);
                    if (string.Equals(dirName, "charts", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(dirName, "chart", StringComparison.OrdinalIgnoreCase))
                    {
                        TryAddDir(parent.FullName);
                    }
                }
            }
            catch (Exception)
            {
            }

            return result;
        }

        /// <summary>
        /// Safely resolves an untrusted instrument filename against <paramref name="searchDirs"/>,
        /// preferring <paramref name="preferredDirIndex"/> (updated on hit for O(1) resolution
        /// on large 400+ keysound charts) and falling back across common audio extensions.
        /// Returns false if the name is unsafe (traversal/UNC/absolute) or does not exist.
        /// </summary>
        public static bool TryResolveSoundFile(
            IReadOnlyList<string> searchDirs,
            string instrumentName,
            ref int preferredDirIndex,
            out string fullPath,
            out bool blockedUnsafe)
        {
            fullPath = null;
            blockedUnsafe = false;
            if (searchDirs == null || searchDirs.Count == 0 || string.IsNullOrWhiteSpace(instrumentName))
            {
                return false;
            }

            // Validate safety once against the first directory before probing disk.
            if (!TryResolveContainedPath(searchDirs[0], instrumentName, out _))
            {
                blockedUnsafe = true;
                return false;
            }

            // Pass 1: exact filename match across candidate directories (preferred directory first).
            if (TryFindExisting(searchDirs, instrumentName, ref preferredDirIndex, out fullPath))
            {
                return true;
            }

            // Pass 2: alternate audio extension match (.ogg / .wav / .flac / .mp3).
            string ext;
            string stemPath;
            try
            {
                ext = Path.GetExtension(instrumentName);
                stemPath = string.IsNullOrEmpty(ext)
                    ? instrumentName
                    : instrumentName.Substring(0, instrumentName.Length - ext.Length);
            }
            catch (ArgumentException)
            {
                return false;
            }

            for (int e = 0; e < FallbackAudioExtensions.Length; e++)
            {
                string altExt = FallbackAudioExtensions[e];
                if (string.Equals(ext, altExt, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (TryFindExisting(searchDirs, stemPath + altExt, ref preferredDirIndex, out fullPath))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryFindExisting(
            IReadOnlyList<string> searchDirs,
            string relativeName,
            ref int preferredDirIndex,
            out string fullPath)
        {
            fullPath = null;
            int count = searchDirs.Count;
            int pref = (preferredDirIndex >= 0 && preferredDirIndex < count) ? preferredDirIndex : 0;

            if (TryResolveContainedPath(searchDirs[pref], relativeName, out string candidate) &&
                File.Exists(candidate))
            {
                fullPath = candidate;
                preferredDirIndex = pref;
                return true;
            }

            for (int i = 0; i < count; i++)
            {
                if (i == pref) continue;
                if (TryResolveContainedPath(searchDirs[i], relativeName, out candidate) &&
                    File.Exists(candidate))
                {
                    fullPath = candidate;
                    preferredDirIndex = i;
                    return true;
                }
            }
            return false;
        }

        public static bool TryResolveContainedPath(
            string baseDirectory,
            string relativePath,
            out string fullPath)
        {
            fullPath = null;
            if (string.IsNullOrWhiteSpace(baseDirectory) || string.IsNullOrWhiteSpace(relativePath))
            {
                return false;
            }

            string candidateName = relativePath.Trim();
            if (candidateName.Length == 0 ||
                candidateName[0] == '\\' ||
                candidateName[0] == '/' ||
                candidateName.IndexOf(':') >= 0)
            {
                return false;
            }

            for (int i = 0; i < candidateName.Length; i++)
            {
                char c = candidateName[i];
                if (c < 0x20 || c == '\0')
                {
                    return false;
                }
            }

            if (candidateName.IndexOfAny(InvalidPathChars) >= 0 || ContainsReservedDeviceSegment(candidateName))
            {
                return false;
            }

            try
            {
                if (Path.IsPathRooted(candidateName))
                {
                    return false;
                }

                string normalizedBaseDir = NormalizeDirectoryPath(baseDirectory);
                string normalizedBase = normalizedBaseDir.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                    ? normalizedBaseDir
                    : normalizedBaseDir + Path.DirectorySeparatorChar;
                string combined = Path.GetFullPath(Path.Combine(normalizedBaseDir, candidateName));

                if (combined.Length <= normalizedBase.Length ||
                    !combined.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (HasReparsePointInsideBase(normalizedBase, combined))
                {
                    return false;
                }

                fullPath = combined;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool ContainsReservedDeviceSegment(string relativePath)
        {
            string[] segments = relativePath.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < segments.Length; i++)
            {
                string seg = segments[i].Trim().TrimEnd('.');
                int dot = seg.IndexOf('.');
                string stem = dot >= 0 ? seg.Substring(0, dot) : seg;
                if (ReservedDeviceNames.Contains(stem))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasReparsePointInsideBase(string normalizedBaseWithSep, string combinedFullPath)
        {
            string relative = combinedFullPath.Substring(normalizedBaseWithSep.Length);
            string[] segments = relative.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            string current = normalizedBaseWithSep.TrimEnd(Path.DirectorySeparatorChar);
            if (current.Length == 2 && current[1] == ':')
            {
                current += Path.DirectorySeparatorChar;
            }

            for (int i = 0; i < segments.Length; i++)
            {
                current = Path.Combine(current, segments[i]);
                if (File.Exists(current) || Directory.Exists(current))
                {
                    FileAttributes attrs = File.GetAttributes(current);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        return true;
                    }
                }
                else
                {
                    break;
                }
            }
            return false;
        }
    }
}
