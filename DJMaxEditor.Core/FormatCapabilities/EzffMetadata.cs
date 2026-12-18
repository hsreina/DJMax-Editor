using System.Collections.Generic;

namespace DJMaxEditor.Files.Ez2On
{
    /// <summary>
    /// EZ2ON REBOOT: R / EZ2DJ native EZFF (.ez + .ezi) metadata retained beside
    /// <see cref="DJMax.PlayerData"/> so open -&gt; edit -&gt; save preserves header fields,
    /// keysound 0 mapping, and original track layout.
    /// </summary>
    public sealed class EzffMetadata
    {
        public string Title { get; set; } = string.Empty;

        public byte MajorVersion { get; set; } = 0;

        public byte MinorVersion { get; set; } = 8;

        public ushort OriginalResolution { get; set; } = 192;

        public ushort OriginalTrackCount { get; set; } = 64;

        public int DetectedKeyCount { get; set; } = 4;

        /// <summary>
        /// When the companion <c>.ezi</c> defines keysound ID <c>0</c> (commonly <c>MR.wav</c>),
        /// it is remapped to this non-zero editor <c>InsNum</c> because <c>InsNum == 0</c> is
        /// reserved for <c>"none"</c> in the editor's audio table.
        /// </summary>
        public ushort? ZeroKeysoundMappedInsNum { get; set; }

        /// <summary>Original per-keysound flag field from the <c>.ezi</c> table (second column).</summary>
        public Dictionary<int, int> KeysoundFlags { get; } = new Dictionary<int, int>();
    }
}
