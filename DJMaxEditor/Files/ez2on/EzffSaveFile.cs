using System;
using System.IO;
using System.Text;
using System.Windows.Forms;
using DJMaxEditor.DJMax;

namespace DJMaxEditor.Files.Ez2On
{
    internal sealed class EzffSaveFile : ISaveFile
    {
        public bool Save(string filename, PlayerData playerData)
        {
            if (string.IsNullOrWhiteSpace(filename) || playerData == null)
            {
                return false;
            }

            // Never allow binary EZFF output to overwrite a companion text .ezi keysound table.
            string targetEzPath = filename;
            if (string.Equals(Path.GetExtension(targetEzPath), ".ezi", StringComparison.OrdinalIgnoreCase))
            {
                targetEzPath = Path.ChangeExtension(targetEzPath, ".ez");
            }

            string stem = Path.GetFileNameWithoutExtension(targetEzPath);
            string titleOverride = playerData.EzffMetadata != null && !string.IsNullOrWhiteSpace(playerData.EzffMetadata.Title)
                ? null
                : stem;
            string eziText;
            byte[] ezBytes = EzffChartSerializer.Serialize(playerData, out eziText, titleOverride);

            WriteBytesAtomically(targetEzPath, ezBytes);

            if (!string.IsNullOrEmpty(eziText))
            {
                string dir = Path.GetDirectoryName(targetEzPath);
                string eziPath = string.IsNullOrEmpty(dir)
                    ? (stem + ".ezi")
                    : Path.Combine(dir, stem + ".ezi");
                WriteBytesAtomically(eziPath, new UTF8Encoding(false).GetBytes(eziText));
            }
            return true;
        }

        private static void WriteBytesAtomically(string path, byte[] data)
        {
            string fullPath = Path.GetFullPath(path);
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string temporary = Path.Combine(
                string.IsNullOrEmpty(dir) ? "." : dir,
                "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temporary, data);
                if (File.Exists(fullPath))
                {
                    File.Replace(temporary, fullPath, null);
                }
                else
                {
                    File.Move(temporary, fullPath);
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(temporary))
                    {
                        File.Delete(temporary);
                    }
                }
                catch
                {
                }
            }
        }

        public string GetName() => "ezff";
        public string GetDescription() => "EZ2ON / EZ2DJ Native Chart (EZFF)";
        public string GetExtension() => "ez";
        public Form GetSettingsForm() => null;
    }
}
