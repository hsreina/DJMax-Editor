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

            string stem = Path.GetFileNameWithoutExtension(filename);
            string eziText;
            byte[] ezBytes = EzffChartSerializer.Serialize(playerData, out eziText, stem);

            File.WriteAllBytes(filename, ezBytes);

            if (!string.IsNullOrEmpty(eziText))
            {
                string dir = Path.GetDirectoryName(filename);
                string eziPath = string.IsNullOrEmpty(dir)
                    ? (stem + ".ezi")
                    : Path.Combine(dir, stem + ".ezi");
                File.WriteAllText(eziPath, eziText, new UTF8Encoding(false));
            }
            return true;
        }

        public string GetName() => "ezff";
        public string GetDescription() => "EZ2ON / EZ2DJ Native Chart (EZFF)";
        public string GetExtension() => "ez";
        public Form GetSettingsForm() => null;
    }
}
