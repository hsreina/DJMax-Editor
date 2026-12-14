using DJMaxEditor.DJMax;

namespace DJMaxEditor.Files.Tech
{
    internal enum TechnikaNoteKind
    {
        Unknown,
        Basic,
        Drag,
        ChainHead,
        ChainNode,
        RepeatHead,
        RepeatHeadHold,
        Repeat,
        RepeatHold,
        Hold
    }

    internal static class TechnikaNoteClassifier
    {
        public static TechnikaNoteKind Classify(EventData source, bool isTechmaniaSource = false)
        {
            if (source == null || source.EventType != EventType.Note)
            {
                return TechnikaNoteKind.Unknown;
            }

            // TECHMANIA taps carry VirtualDuration == 0, while .pt taps carry Duration == 6 (36 vticks).
            bool hasDuration = isTechmaniaSource ? source.VirtualDuration > 0 : source.Duration > 6;

            switch (source.Attribute)
            {
                case 0:
                    return hasDuration
                        ? TechnikaNoteKind.Drag
                        : TechnikaNoteKind.Basic;
                case 5:
                    return TechnikaNoteKind.ChainHead;
                case 6:
                    return TechnikaNoteKind.ChainNode;
                case 10:
                    return hasDuration
                        ? TechnikaNoteKind.RepeatHeadHold
                        : TechnikaNoteKind.RepeatHead;
                case 11:
                    return hasDuration
                        ? TechnikaNoteKind.RepeatHold
                        : TechnikaNoteKind.Repeat;
                case 12:
                    return TechnikaNoteKind.Hold;
                default:
                    return TechnikaNoteKind.Unknown;
            }
        }
    }
}
