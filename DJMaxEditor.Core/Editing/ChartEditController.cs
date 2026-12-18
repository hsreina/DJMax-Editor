using System.Collections.Generic;
using DJMaxEditor.DJMax;
using DJMaxEditor.Undo.Action;

namespace DJMaxEditor.Editor
{
    /// <summary>
    /// Shared UI mutation boundary. It validates an entire logical operation before
    /// handing one undoable action to the existing UndoManager.
    /// </summary>
    public sealed class ChartEditController
    {
        private readonly EditorDocumentContext _document;
        private readonly UndoManager _undo;

        internal ChartEditController(EditorDocumentContext document, UndoManager undo)
        {
            _document = document;
            _undo = undo;
        }

        public bool MoveSelection(int trackDelta, int virtualTickDelta)
        {
            return MoveSelection(trackDelta, virtualTickDelta, null);
        }

        public bool MoveSelection(int trackDelta, int virtualTickDelta, object undoGroupKey)
        {
            if ((trackDelta == 0 && virtualTickDelta == 0) ||
                !CanMutateSelection())
            {
                return false;
            }

            var moves = new List<MoveEventsAction.EventMove>();
            foreach (EventData item in _document.Selection.Items)
            {
                long destinationTrack = (long)item.TrackId + trackDelta;
                long destinationTick = (long)item.VirtualTick + virtualTickDelta;
                if (destinationTrack < 0 ||
                    destinationTrack >= _document.Model.Tracks.Count ||
                    destinationTick < 0 ||
                    destinationTick > int.MaxValue)
                {
                    return false;
                }

                moves.Add(new MoveEventsAction.EventMove(
                    item,
                    item.TrackId,
                    item.VirtualTick,
                    (uint)destinationTrack,
                    (int)destinationTick));
            }

            _undo.ExecAction(new MoveEventsAction(_document.Model, moves, undoGroupKey));
            return true;
        }

        /// <summary>
        /// Moves an explicit list of events to validated target tracks/ticks as one atomic
        /// undoable entry. Supports non-contiguous visual lane mappings (e.g. EZ2ON 8K BMS
        /// channels 16,11..15,18,19) and horizontal mirroring across playable columns.
        /// </summary>
        public bool MoveEventsExplicit(IReadOnlyList<MoveEventsAction.EventMove> moves, object undoGroupKey = null)
        {
            if (moves == null || moves.Count == 0 || !CanEditDocument())
            {
                return false;
            }

            var validated = new List<MoveEventsAction.EventMove>(moves.Count);
            int trackCount = _document.Model.Tracks.Count;
            for (int i = 0; i < moves.Count; i++)
            {
                MoveEventsAction.EventMove move = moves[i];
                if (move == null ||
                    move.Item == null ||
                    move.SourceTrack >= trackCount ||
                    move.SourceTick < 0 ||
                    move.DestinationTrack >= trackCount ||
                    move.DestinationTick < 0)
                {
                    return false;
                }
                if (move.SourceTrack == move.DestinationTrack && move.SourceTick == move.DestinationTick)
                {
                    continue;
                }
                validated.Add(move);
            }

            if (validated.Count == 0)
            {
                return false;
            }

            _undo.ExecAction(new MoveEventsAction(_document.Model, validated, undoGroupKey));
            return true;
        }

        public bool ResizeEventsExplicit(IReadOnlyList<ResizeEventsAction.EventResize> resizes, object undoGroupKey = null)
        {
            if (resizes == null || resizes.Count == 0 || !CanEditDocument())
            {
                return false;
            }

            var validated = new List<ResizeEventsAction.EventResize>(resizes.Count);
            for (int i = 0; i < resizes.Count; i++)
            {
                ResizeEventsAction.EventResize resize = resizes[i];
                if (resize == null || resize.Item == null || resize.Item.EventType != EventType.Note || resize.DestinationDuration == 0)
                {
                    return false;
                }
                if (resize.SourceDuration == resize.DestinationDuration)
                {
                    continue;
                }
                validated.Add(resize);
            }

            if (validated.Count == 0)
            {
                return false;
            }

            _undo.ExecAction(new ResizeEventsAction(validated, undoGroupKey));
            return true;
        }

        /// <summary>
        /// Applies an explicit batch of event moves and duration resizes as a single atomic
        /// undoable history entry (used by VSRG Quantize, Time Stretch, and LN Overlap Trim).
        /// </summary>
        public bool TransformEventsExplicit(
            IReadOnlyList<MoveEventsAction.EventMove> moves,
            IReadOnlyList<ResizeEventsAction.EventResize> resizes)
        {
            if (!CanEditDocument())
            {
                return false;
            }

            var validMoves = new List<MoveEventsAction.EventMove>();
            int trackCount = _document.Model.Tracks.Count;
            if (moves != null)
            {
                for (int i = 0; i < moves.Count; i++)
                {
                    MoveEventsAction.EventMove move = moves[i];
                    if (move == null ||
                        move.Item == null ||
                        move.SourceTrack >= trackCount ||
                        move.SourceTick < 0 ||
                        move.DestinationTrack >= trackCount ||
                        move.DestinationTick < 0)
                    {
                        return false;
                    }
                    if (move.SourceTrack == move.DestinationTrack && move.SourceTick == move.DestinationTick)
                    {
                        continue;
                    }
                    validMoves.Add(move);
                }
            }

            var validResizes = new List<ResizeEventsAction.EventResize>();
            if (resizes != null)
            {
                for (int i = 0; i < resizes.Count; i++)
                {
                    ResizeEventsAction.EventResize resize = resizes[i];
                    if (resize == null || resize.Item == null || resize.Item.EventType != EventType.Note || resize.DestinationDuration == 0)
                    {
                        return false;
                    }
                    if (resize.SourceDuration == resize.DestinationDuration)
                    {
                        continue;
                    }
                    validResizes.Add(resize);
                }
            }

            if (validMoves.Count == 0 && validResizes.Count == 0)
            {
                return false;
            }

            if (validMoves.Count > 0 && validResizes.Count > 0)
            {
                var composite = new CompositeUndoAction(new UndoRedoAction[]
                {
                    new MoveEventsAction(_document.Model, validMoves, null),
                    new ResizeEventsAction(validResizes, null)
                });
                _undo.ExecAction(composite);
            }
            else if (validMoves.Count > 0)
            {
                _undo.ExecAction(new MoveEventsAction(_document.Model, validMoves, null));
            }
            else
            {
                _undo.ExecAction(new ResizeEventsAction(validResizes, null));
            }
            return true;
        }

        public bool RemoveEvents(IEnumerable<EventData> events)
        {
            if (events == null || !CanEditDocument())
            {
                return false;
            }

            var list = new List<EventData>();
            foreach (EventData item in events)
            {
                if (item != null)
                {
                    list.Add(item);
                }
            }
            if (list.Count == 0)
            {
                return false;
            }

            _undo.ExecAction(new RemoveEventAction(_document.Model, list.ToArray()));
            _document.Selection.RemoveRange(list);
            return true;
        }

        public bool DeleteSelection()
        {
            if (!CanMutateSelection())
            {
                return false;
            }

            var selected = new EventData[_document.Selection.Count];
            _document.Selection.Items.CopyTo(selected, 0);
            _undo.ExecAction(new RemoveEventAction(_document.Model, selected));
            _document.Selection.Clear();
            return true;
        }

        public EventData CreateEvent(EventData template, uint trackIndex, int virtualTick)
        {
            if (!CanEditDocument() ||
                template == null ||
                virtualTick < 0 ||
                trackIndex >= _document.Model.Tracks.Count)
            {
                return null;
            }

            var created = (EventData)template.Clone();
            created.TrackId = trackIndex;
            created.VirtualTick = virtualTick;
            if (!AddEvents(new[] { created }))
            {
                return null;
            }
            return created;
        }

        public bool ResizeSelection(int virtualDurationDelta)
        {
            return ResizeSelection(virtualDurationDelta, null);
        }

        public bool ResizeSelection(int virtualDurationDelta, object undoGroupKey)
        {
            if (virtualDurationDelta == 0 || !CanMutateSelection())
            {
                return false;
            }

            var resizes = new List<ResizeEventsAction.EventResize>();
            foreach (EventData item in _document.Selection.Items)
            {
                if (item.EventType != EventType.Note)
                {
                    return false;
                }

                long duration = (long)item.VirtualDuration + virtualDurationDelta;
                if (duration <= 0 || duration > ushort.MaxValue)
                {
                    return false;
                }
                resizes.Add(new ResizeEventsAction.EventResize(
                    item,
                    item.VirtualDuration,
                    (ushort)duration));
            }

            _undo.ExecAction(new ResizeEventsAction(resizes, undoGroupKey));
            return true;
        }

        public bool SetSelectionAttribute(byte attribute)
        {
            if (!CanMutateSelection())
            {
                return false;
            }

            var changes = new List<SetEventAttributesAction.EventAttributeChange>();
            foreach (EventData item in _document.Selection.Items)
            {
                if (item.Attribute == attribute)
                {
                    continue;
                }
                changes.Add(new SetEventAttributesAction.EventAttributeChange(
                    item,
                    item.Attribute,
                    attribute));
            }
            if (changes.Count == 0)
            {
                return false;
            }
            _undo.ExecAction(new SetEventAttributesAction(changes));
            return true;
        }

        public bool SetSelectionVolume(byte volume)
        {
            return SetSelectionProperty(SetEventPropertiesAction.EventPropertyKind.Volume, volume);
        }

        public bool SetSelectionVel(byte vel)
        {
            return SetSelectionProperty(SetEventPropertiesAction.EventPropertyKind.Vel, vel);
        }

        public bool SetSelectionPan(byte pan)
        {
            return SetSelectionProperty(SetEventPropertiesAction.EventPropertyKind.Pan, pan);
        }

        public bool SetSelectionDuration(ushort duration)
        {
            if (!CanMutateSelection() ||
                duration > ushort.MaxValue / EventData.VirtualTickSize)
            {
                return false;
            }

            ushort targetVirtualDuration = (ushort)(duration * EventData.VirtualTickSize);
            var changes = new List<SetEventPropertiesAction.EventPropertyChange>();
            foreach (EventData item in _document.Selection.Items)
            {
                if (item.EventType != EventType.Note || item.VirtualDuration == targetVirtualDuration)
                {
                    continue;
                }
                changes.Add(new SetEventPropertiesAction.EventPropertyChange(
                    item,
                    SetEventPropertiesAction.EventPropertyKind.VirtualDuration,
                    item.VirtualDuration,
                    targetVirtualDuration));
            }
            if (changes.Count == 0)
            {
                return false;
            }
            _undo.ExecAction(new SetEventPropertiesAction(changes));
            return true;
        }

        public bool SetSelectionTempo(float tempo)
        {
            if (!CanMutateSelection() ||
                float.IsNaN(tempo) ||
                float.IsInfinity(tempo) ||
                tempo <= 0f)
            {
                return false;
            }

            var changes = new List<SetEventPropertiesAction.EventPropertyChange>();
            foreach (EventData item in _document.Selection.Items)
            {
                if (item.EventType != EventType.Tempo || item.Tempo == tempo)
                {
                    continue;
                }
                changes.Add(new SetEventPropertiesAction.EventPropertyChange(
                    item,
                    SetEventPropertiesAction.EventPropertyKind.Tempo,
                    item.Tempo,
                    tempo));
            }
            if (changes.Count == 0)
            {
                return false;
            }
            _undo.ExecAction(new SetEventPropertiesAction(changes));
            return true;
        }

        public bool SetSelectionBeat(ushort beat)
        {
            if (!CanMutateSelection())
            {
                return false;
            }

            var changes = new List<SetEventPropertiesAction.EventPropertyChange>();
            foreach (EventData item in _document.Selection.Items)
            {
                if (item.EventType != EventType.Beat || item.Beat == beat)
                {
                    continue;
                }
                changes.Add(new SetEventPropertiesAction.EventPropertyChange(
                    item,
                    SetEventPropertiesAction.EventPropertyKind.Beat,
                    item.Beat,
                    beat));
            }
            if (changes.Count == 0)
            {
                return false;
            }
            _undo.ExecAction(new SetEventPropertiesAction(changes));
            return true;
        }

        public bool SetSelectionInstrument(InstrumentData instrument)
        {
            if (!CanMutateSelection() || instrument == null)
            {
                return false;
            }

            var changes = new List<SetSoundsAction.EventSoundChange>();
            foreach (EventData item in _document.Selection.Items)
            {
                if (object.ReferenceEquals(item.Instrument, instrument))
                {
                    continue;
                }
                changes.Add(new SetSoundsAction.EventSoundChange(item, item.Instrument, instrument));
            }
            if (changes.Count == 0)
            {
                return false;
            }
            _undo.ExecAction(new SetSoundsAction(changes));
            return true;
        }

        private bool SetSelectionProperty(SetEventPropertiesAction.EventPropertyKind property, int value)
        {
            if (!CanMutateSelection())
            {
                return false;
            }

            var changes = new List<SetEventPropertiesAction.EventPropertyChange>();
            foreach (EventData item in _document.Selection.Items)
            {
                int previous;
                switch (property)
                {
                    case SetEventPropertiesAction.EventPropertyKind.Volume:
                        previous = item.Volume;
                        break;
                    case SetEventPropertiesAction.EventPropertyKind.Vel:
                        previous = item.Vel;
                        break;
                    default:
                        previous = item.Pan;
                        break;
                }
                if (previous == value)
                {
                    continue;
                }
                changes.Add(new SetEventPropertiesAction.EventPropertyChange(
                    item,
                    property,
                    previous,
                    value));
            }
            if (changes.Count == 0)
            {
                return false;
            }
            _undo.ExecAction(new SetEventPropertiesAction(changes));
            return true;
        }

        internal bool AddEvents(IEnumerable<EventData> events)
        {
            return AddEvents(events, null);
        }

        internal bool AddEvents(IEnumerable<EventData> events, List<InstrumentData> addedInstruments)
        {
            if (!CanEditDocument() || events == null)
            {
                return false;
            }

            var additions = new List<EventData>();
            foreach (EventData item in events)
            {
                if (item == null ||
                    item.VirtualTick < 0 ||
                    item.TrackId >= _document.Model.Tracks.Count)
                {
                    return false;
                }
                additions.Add(item);
            }
            if (additions.Count == 0)
            {
                return false;
            }

            _undo.ExecAction(new AddEventAction(_document.Model, additions, addedInstruments));
            _document.Selection.Replace(additions);
            return true;
        }

        private bool CanEditDocument()
        {
            return DocumentMutationGuard.CanMutate(_document.Model, true, out _);
        }

        private bool CanMutateSelection()
        {
            return CanEditDocument() &&
                _document.Selection.Count > 0;
        }
    }
}
