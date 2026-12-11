using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using DJMaxEditor.DJMax;

namespace DJMaxEditor.Editor
{
    /// <summary>
    /// In-memory chart clipboard. It never serializes events or touches the system clipboard.
    /// The copied events are stored application-wide, so a selection copied in one
    /// document can be pasted into any other open document.
    /// </summary>
    public sealed class ChartClipboardService
    {
        private sealed class SharedClipboardStore
        {
            public readonly List<EventData> Templates = new List<EventData>();
            public int BaseTick;
            public WeakReference<EditorDocumentContext> SourceDocument;
        }

        private static readonly SharedClipboardStore _shared = new SharedClipboardStore();

        private readonly EditorDocumentContext _document;

        internal ChartClipboardService(EditorDocumentContext document)
        {
            _document = document;
        }

        public bool HasEvents
        {
            get { return _shared.Templates.Count > 0; }
        }

        public bool CopySelection()
        {
            if (_document.Selection.Count == 0)
            {
                return false;
            }

            _shared.Templates.Clear();
            _shared.BaseTick = int.MaxValue;
            _shared.SourceDocument = new WeakReference<EditorDocumentContext>(_document);
            foreach (EventData selected in _document.Selection.Items)
            {
                var clone = (EventData)selected.Clone();
                _shared.Templates.Add(clone);
                if (clone.VirtualTick < _shared.BaseTick)
                {
                    _shared.BaseTick = clone.VirtualTick;
                }
            }
            return true;
        }

        public bool CutSelection()
        {
            return CopySelection() && _document.Edits.DeleteSelection();
        }

        public IList<EventData> DuplicateSelection(int virtualTickOffset)
        {
            if (_document.Selection.Count == 0 || virtualTickOffset <= 0)
            {
                return new ReadOnlyCollection<EventData>(new List<EventData>());
            }

            int earliestTick = int.MaxValue;
            foreach (EventData selected in _document.Selection.Items)
            {
                earliestTick = Math.Min(earliestTick, selected.VirtualTick);
            }

            long destination = (long)earliestTick + virtualTickOffset;
            if (destination < 0 || destination > int.MaxValue)
            {
                return new ReadOnlyCollection<EventData>(new List<EventData>());
            }

            if (!CopySelection())
            {
                return new ReadOnlyCollection<EventData>(new List<EventData>());
            }
            return PasteAt((int)destination);
        }

        public IList<EventData> PasteAt(int destinationVirtualTick)
        {
            if (!HasEvents ||
                destinationVirtualTick < 0 ||
                !DocumentMutationGuard.CanMutate(_document.Model, true, out _) ||
                _document.Model.Tracks == null ||
                _document.Model.Tracks.Count == 0)
            {
                return new ReadOnlyCollection<EventData>(new List<EventData>());
            }

            long lastTrack = (long)_document.Model.Tracks.Count - 1;
            EditorDocumentContext sourceDoc = null;
            _shared.SourceDocument?.TryGetTarget(out sourceDoc);
            // Same-document paste lands at the requested tick; pasting into a
            // different document keeps the events at their original positions.
            bool foreignDocument = !object.ReferenceEquals(sourceDoc, _document);

            var targetTicks = new int[_shared.Templates.Count];
            for (int i = 0; i < _shared.Templates.Count; i++)
            {
                EventData template = _shared.Templates[i];
                long tick = foreignDocument
                    ? template.VirtualTick
                    : (long)destinationVirtualTick + (template.VirtualTick - _shared.BaseTick);
                if (tick < 0 || tick > int.MaxValue)
                {
                    return new ReadOnlyCollection<EventData>(new List<EventData>());
                }
                targetTicks[i] = (int)tick;
            }

            var events = new List<EventData>(_shared.Templates.Count);
            var addedInstruments = new List<InstrumentData>();
            for (int i = 0; i < _shared.Templates.Count; i++)
            {
                EventData template = _shared.Templates[i];
                var clone = (EventData)template.Clone();
                clone.VirtualTick = targetTicks[i];
                if (clone.TrackId > (uint)lastTrack)
                {
                    clone.TrackId = (uint)lastTrack;
                }
                clone.Instrument = ResolveInstrument(template.Instrument, addedInstruments);
                events.Add(clone);
            }

            if (!_document.Edits.AddEvents(events, addedInstruments))
            {
                return new ReadOnlyCollection<EventData>(new List<EventData>());
            }
            return new ReadOnlyCollection<EventData>(events);
        }

        // Pasted notes must reference instruments owned by the destination document:
        // reuse the instrument with the same InsNum when it exists, otherwise stage it
        // to be committed together with the undoable add action.
        private InstrumentData ResolveInstrument(InstrumentData source, List<InstrumentData> pendingAdditions)
        {
            if (source == null)
            {
                return null;
            }

            var instruments = _document.Model.Instruments;
            for (int i = 0; i < instruments.Count; i++)
            {
                InstrumentData existing = instruments[i];
                if (existing != null && existing.InsNum == source.InsNum)
                {
                    return existing;
                }
            }

            for (int i = 0; i < pendingAdditions.Count; i++)
            {
                if (pendingAdditions[i].InsNum == source.InsNum)
                {
                    return pendingAdditions[i];
                }
            }

            var created = new InstrumentData { InsNum = source.InsNum, Name = source.Name };
            pendingAdditions.Add(created);
            return created;
        }
    }
}
