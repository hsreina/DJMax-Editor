using System;
using System.IO;

namespace DJMaxEditor.Files
{
    /// <summary>
    /// Resolves untrusted relative asset paths from chart files while guaranteeing the
    /// resolved path stays strictly inside the chart directory (blocking path traversal,
    /// absolute paths, drive-relative paths, UNC/SMB shares, ADS colons, and control chars).
    /// </summary>
    internal static class SafeChartPath
    {
        private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();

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

            if (candidateName.IndexOfAny(InvalidPathChars) >= 0)
            {
                return false;
            }

            try
            {
                if (Path.IsPathRooted(candidateName))
                {
                    return false;
                }

                string normalizedBase = Path.GetFullPath(baseDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                string combined = Path.GetFullPath(Path.Combine(baseDirectory, candidateName));

                if (combined.Length <= normalizedBase.Length ||
                    !combined.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase))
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
    }
}
