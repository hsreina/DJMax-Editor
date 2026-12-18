using System;
using System.IO;
using System.Text;
using System.Windows.Forms;
using DJMaxEditor.DJMax;

namespace DJMaxEditor.Files.Ez2On
{
    internal sealed class EzffOpenFile : IOpenFile
    {
        public bool Open(string filename, out PlayerData playerData)
        {
            try
            {
                byte[] data = SafeChartPath.ReadFileBytesBounded(filename);
                string stem = Path.GetFileNameWithoutExtension(filename);

                if (IsEzffBinary(data))
                {
                    string eziText = TryReadCompanionEzi(filename);
                    playerData = EzffChartSerializer.Parse(data, eziText, stem);
                    return true;
                }

                // Opening a .ezi keysound table directly: pair with its sibling .ez chart when
                // present; otherwise open the keysound list standalone (read-only) so samples can
                // still be browsed and auditioned in the Sounds panel.
                string directEziText = DecodeEziBytes(data);
                if (TryResolveCompanionEz(filename, out string companionEz))
                {
                    byte[] ezBytes = SafeChartPath.ReadFileBytesBounded(companionEz);
                    if (IsEzffBinary(ezBytes))
                    {
                        playerData = EzffChartSerializer.Parse(ezBytes, directEziText, stem);
                        return true;
                    }
                }

                playerData = EzffChartSerializer.ParseStandaloneEzi(directEziText, stem);
                return true;
            }
            catch (ChartLoadException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ChartLoadException(ChartLoadError.Unexpected,
                    "The EZ2ON EZFF (.ez / .ezi) file could not be read.", null, ex);
            }
        }

        internal static bool IsEzffBinary(byte[] data)
        {
            return data != null && data.Length >= 4 &&
                data[0] == (byte)'E' && data[1] == (byte)'Z' &&
                data[2] == (byte)'F' && data[3] == (byte)'F';
        }

        internal static bool TryResolveCompanionEz(string eziFilePath, out string companionEzPath)
        {
            companionEzPath = null;
            if (string.IsNullOrWhiteSpace(eziFilePath)) return false;
            try
            {
                string dir = Path.GetDirectoryName(eziFilePath);
                string ezName = Path.GetFileNameWithoutExtension(eziFilePath) + ".ez";
                if (string.IsNullOrEmpty(dir) ||
                    !SafeChartPath.TryResolveContainedPath(dir, ezName, out string candidate) ||
                    !File.Exists(candidate))
                {
                    return false;
                }
                companionEzPath = candidate;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string TryReadCompanionEzi(string ezFilePath)
        {
            if (string.IsNullOrWhiteSpace(ezFilePath)) return null;
            try
            {
                string dir = Path.GetDirectoryName(ezFilePath);
                string eziName = Path.GetFileNameWithoutExtension(ezFilePath) + ".ezi";
                if (string.IsNullOrEmpty(dir) ||
                    !SafeChartPath.TryResolveContainedPath(dir, eziName, out string eziPath) ||
                    !File.Exists(eziPath))
                {
                    return null;
                }

                return DecodeEziBytes(SafeChartPath.ReadFileBytesBounded(eziPath));
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string DecodeEziBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding(949).GetString(bytes);
            }
        }

        public string GetName() => "ezff";
        public string GetDescription() => "EZ2ON / EZ2DJ Native Chart (EZFF)";
        public string GetExtension() => "ez;ezi";
        public Form GetSettingsForm() => null;
    }
}
