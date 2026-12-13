using DJMaxEditor.DJMax;
using DJMaxEditor.Files.FormatDetection;
using DJMaxEditor.Modes;

namespace DJMaxEditor.Editor
{
    /// <summary>
    /// Immutable view of what the current document may safely do. This supplements, and never
    /// replaces, the existing save-time read-only guard.
    /// </summary>
    public sealed class DocumentCapabilities
    {
        private DocumentCapabilities()
        {
        }

        public ChartFormat? SourceFormat { get; private set; }

        public bool IsEncrypted { get; private set; }

        public bool IsReadOnly { get; private set; }

        public bool IsRespectV { get; private set; }

        public bool CanEdit { get; private set; }

        public bool CanSave { get; private set; }

        public bool CanConvert { get; private set; }

        /// <summary>
        /// Human-readable detected game and mode label inferred from container format,
        /// track layout, and note attributes (e.g. "DJMAX RESPECT V 8B +SIDE",
        /// "DJMAX TECHNIKA Q (2-LINE)", "DJMAX TECHNIKA (4-LINE)", "DJMAX TRILOGY 6K").
        /// </summary>
        public string GameDisplayName { get; private set; }

        public string StatusLabel { get; private set; }

        public string EditBlockReason { get; private set; }

        public static DocumentCapabilities Resolve(PlayerData model)
        {
            if (model == null)
            {
                return new DocumentCapabilities
                {
                    GameDisplayName = "NO DOCUMENT",
                    StatusLabel = "NO DOCUMENT",
                    EditBlockReason = "Open a chart before editing."
                };
            }

            bool isTrailerContainer = model.SourceFormat == ChartFormat.TrailerRespectV;
            bool isRespectVVsrg = VsrgModeResolver.IsRespectVVsrgChart(model);
            bool canEdit = !model.IsReadOnly;

            string gameDisplayName = ResolveGameDisplayName(model, isRespectVVsrg);
            string statusLabel;
            string editBlockReason;

            if (isTrailerContainer)
            {
                if (isRespectVVsrg)
                {
                    VsrgModeProfile profile = VsrgModeResolver.Resolve(model, VsrgGameStyle.DjmaxRespectV);
                    statusLabel = canEdit
                        ? ("RESPECT V " + profile.KeyCount + "B - EDITABLE")
                        : ("RESPECT V " + profile.KeyCount + "B - READ ONLY");
                    editBlockReason = canEdit
                        ? string.Empty
                        : "DJMAX RESPECT V charts are read-only because lossless round-trip compatibility is not verified.";
                }
                else
                {
                    statusLabel = canEdit ? "TECHNIKA Q - EDITABLE" : "TECHNIKA Q - READ ONLY";
                    editBlockReason = canEdit
                        ? string.Empty
                        : "Technika Q charts are read-only because lossless round-trip compatibility is not verified.";
                }
            }
            else
            {
                statusLabel = model.IsReadOnly ? "READ ONLY" : "EDITABLE";
                editBlockReason = canEdit
                    ? string.Empty
                    : "This chart is read-only and cannot be modified.";
            }

            return new DocumentCapabilities
            {
                SourceFormat = model.SourceFormat,
                IsEncrypted = model.Encrypted,
                IsReadOnly = model.IsReadOnly,
                IsRespectV = isTrailerContainer,
                CanEdit = canEdit,
                CanSave = canEdit,
                CanConvert = model.SourceFormat.HasValue,
                GameDisplayName = gameDisplayName,
                StatusLabel = statusLabel,
                EditBlockReason = editBlockReason
            };
        }

        private static string ResolveGameDisplayName(PlayerData model, bool isRespectVVsrg)
        {
            if (!model.SourceFormat.HasValue)
            {
                return "UNKNOWN FORMAT";
            }

            switch (model.SourceFormat.Value)
            {
                case ChartFormat.TrailerRespectV:
                {
                    if (isRespectVVsrg)
                    {
                        VsrgModeProfile profile = VsrgModeResolver.Resolve(model, VsrgGameStyle.DjmaxRespectV);
                        string side = profile.HasSideTracks ? " +SIDE" : string.Empty;
                        return "DJMAX RESPECT V " + profile.KeyCount + "B" + side;
                    }

                    int lines = VsrgModeResolver.DetectTechnikaLineCount(model);
                    return lines > 0
                        ? ("DJMAX TECHNIKA Q (" + lines + "-LINE)")
                        : "DJMAX TECHNIKA Q";
                }

                case ChartFormat.PtffDecrypted:
                case ChartFormat.PtffEncryptedTechnika:
                {
                    if (VsrgModeResolver.IsTrilogyPtffChart(model))
                    {
                        int keys = VsrgModeResolver.DetectTrilogyKeyCount(model);
                        return "DJMAX TRILOGY " + keys + "K";
                    }

                    int lines = VsrgModeResolver.DetectTechnikaLineCount(model);
                    if (lines > 0)
                    {
                        return "DJMAX TECHNIKA (" + lines + "-LINE)";
                    }

                    if (model.SourceFormat.Value == ChartFormat.PtffEncryptedTechnika ||
                        VsrgModeResolver.HasTechnikaSignals(model))
                    {
                        return "DJMAX TECHNIKA";
                    }

                    return "DJMAX PTFF";
                }

                case ChartFormat.TechmaniaTrack:
                {
                    int lanes = (model.TechMetadata != null &&
                                 model.TechMetadata.PlayableLanes >= 2 &&
                                 model.TechMetadata.PlayableLanes <= 4)
                        ? model.TechMetadata.PlayableLanes
                        : VsrgModeResolver.DetectTechnikaLineCount(model);
                    return lanes > 0
                        ? ("TECHMANIA (" + lanes + "-LINE)")
                        : "TECHMANIA";
                }

                case ChartFormat.CyclonXml:
                    return "DJMAX CYCLON";

                case ChartFormat.BmsClassic:
                {
                    if (VsrgModeResolver.IsBmsVsrgChart(model))
                    {
                        VsrgModeProfile profile = VsrgModeResolver.Resolve(model, VsrgGameStyle.Ez2OnReboot);
                        return "BMS / VSRG " + profile.KeyCount + "K";
                    }
                    return "BMS";
                }

                case ChartFormat.Ez2OnEzff:
                {
                    VsrgModeProfile profile = VsrgModeResolver.Resolve(model, VsrgGameStyle.Ez2OnReboot);
                    return "EZ2ON EZFF " + profile.KeyCount + "K";
                }

                default:
                    return model.SourceFormat.Value.ToString();
            }
        }
    }
}
