namespace DJMaxEditor.Files.pt
{
    internal abstract class PTFile
    {
        protected const uint EZTR = 0x52545A45;

        /// <summary>
        /// The retired online UnpackMe service is permanently disabled; all PT encryption
        /// and decryption runs offline via <see cref="PtCodec"/>. Retained for test assertions
        /// proving zero silent network I/O.
        /// </summary>
        public static bool OnlineEnabled = false;

        /// <summary>Always zero — no online requests are ever made.</summary>
        public static int OnlineAttemptCount = 0;
    }
}
