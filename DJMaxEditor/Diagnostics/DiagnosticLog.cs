using System;
using System.IO;
using System.Text;

namespace DJMaxEditor.Diagnostics
{
    /// <summary>
    /// Minimal local diagnostic log. Records format-detection decisions and unexpected failures to a
    /// file next to the executable so problems are diagnosable after the fact. It deliberately records
    /// only metadata (formats, offsets, messages) — never chart or audio *contents* — and never sends
    /// anything anywhere.
    /// </summary>
    public static class DiagnosticLog
    {
        private const long MaxLogBytes = 2L * 1024L * 1024L;
        private static readonly object Gate = new object();
        private static string _path;

        public static string LogPath
        {
            get
            {
                lock (Gate)
                {
                    if (_path == null)
                    {
                        _path = ResolveWritableLogPath();
                    }
                    return _path;
                }
            }
        }

        private static string ResolveWritableLogPath()
        {
            string exeDir = null;
            try { exeDir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location); }
            catch { }

            if (!string.IsNullOrEmpty(exeDir) && CanWriteDirectory(exeDir))
            {
                return Path.Combine(exeDir, "djmaxeditor-diagnostics.log");
            }

            try
            {
                string localAppData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DJMaxEditor");
                Directory.CreateDirectory(localAppData);
                return Path.Combine(localAppData, "djmaxeditor-diagnostics.log");
            }
            catch
            {
                return Path.Combine(Path.GetTempPath(), "djmaxeditor-diagnostics.log");
            }
        }

        private static bool CanWriteDirectory(string directory)
        {
            try
            {
                string probe = Path.Combine(directory, ".diag-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (File.Create(probe, 1, FileOptions.DeleteOnClose))
                {
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void Write(string category, string message)
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{category}] {message}";
            try
            {
                lock (Gate)
                {
                    string path = LogPath;
                    RotateIfOversized(path);
                    using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    using (var sw = new StreamWriter(fs, Encoding.UTF8))
                    {
                        sw.WriteLine(line);
                    }
                }
            }
            catch
            {
                // Diagnostics must never take down the app; swallow logging IO errors only.
            }
        }

        private static void RotateIfOversized(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length >= MaxLogBytes)
                {
                    string backup = path + ".1";
                    if (File.Exists(backup))
                    {
                        File.Delete(backup);
                    }
                    File.Move(path, backup);
                }
            }
            catch
            {
            }
        }

        public static void Exception(string category, Exception ex)
        {
            if (ex == null) { Write(category, "(null exception)"); return; }
            Write(category, ex.ToString());
        }
    }
}
