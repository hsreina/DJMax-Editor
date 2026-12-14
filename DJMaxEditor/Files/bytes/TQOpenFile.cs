using DJMaxEditor.DJMax;
using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace DJMaxEditor.Files.bytes
{
    internal class TQOpenFile : IOpenFile
    {
        public string GetDescription()
        {
            return "Technika Q pattern";
        }

        public string GetExtension()
        {
            return "bytes";
        }

        public string GetName()
        {
            return "Technika Q pattern";
        }

        private bool _renameInst;

        public Form GetSettingsForm()
        {
            var dialog = new OpenSettingsDialog
            {
                RenameInst = _renameInst
            };
            dialog.FormClosed += (sender, args) =>
            {
                if (dialog.DialogResult == DialogResult.OK)
                {
                    _renameInst = dialog.RenameInst;
                }
            };
            return dialog;
        }

        /// <summary>Statistics from the most recent successful open (for diagnostics / UX reporting).</summary>
        public TrailerReadResult LastReadResult { get; private set; }

        public bool Open(string filename, out PlayerData playerData)
        {
            playerData = null;

            if (String.IsNullOrEmpty(filename))
            {
                return false;
            }

            // Bounds-checked, UI-free parse. Typed ChartLoadExceptions propagate to the caller, which
            // turns them into specific diagnostics. Reading never mutates the source file.
            byte[] data = SafeChartPath.ReadFileBytesBounded(filename);
            TrailerReadResult stats;
            playerData = TrailerChartReader.Read(data, _renameInst, out stats);
            LastReadResult = stats;

            DJMaxEditor.Diagnostics.DiagnosticLog.Write("open.trailer",
                $"{System.IO.Path.GetFileName(filename)}: instruments={stats.InstrumentsRead}, tracks={stats.TracksRead}, " +
                $"events={stats.EventsRead}, wav->ogg remapped={stats.AudioRemappedWavToOgg}, " +
                $"renameOption={(_renameInst ? "on" : "off")}, readOnly={playerData.IsReadOnly}");

            return true;
        }
    }
}
