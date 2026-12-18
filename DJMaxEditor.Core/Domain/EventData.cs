using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DJMaxEditor.DJMax
{
    /// <summary>
    /// A DJMax event informations
    /// </summary>
    public class EventData : ICloneable
    {
        /// <summary>
        /// Type of the event
        /// </summary>
        public EventType EventType { get; set; }

        /// <summary>
        /// Associated instrument
        /// </summary>
        public InstrumentData Instrument { get; set; }

        public uint TrackId { get; set; }

        public byte Volume { get; set; }

        public float Tempo { get; set; }

        // EventAttribute enum
        public byte Attribute { get; set; }

        public ushort Beat { get; set; }

        public byte Vel { get; set; }

        public byte Pan { get; set; }

        public ushort Duration
        {
            get => (ushort)(VirtualDuration / VirtualTickSize);
            set
            {
                int scaled = value * VirtualTickSize;
                VirtualDuration = scaled >= ushort.MaxValue ? ushort.MaxValue : (ushort)scaled;
            }
        }

        public int Tick
        {
            get => (VirtualTick / VirtualTickSize);
            set
            {
                long scaled = (long)value * VirtualTickSize;
                if (scaled < int.MinValue)
                {
                    VirtualTick = int.MinValue;
                }
                else if (scaled > int.MaxValue)
                {
                    VirtualTick = int.MaxValue;
                }
                else
                {
                    VirtualTick = (int)scaled;
                }
            }
        }

        public EventData()
        {
            TrackId = 0;
            Volume = 127;
            Attribute = 0;
            Pan = 64;
            Vel = 127;
            Beat = 4;
            Tempo = 140;
            Duration = 6;
        }

        public const byte VirtualTickSize = 6;

        private static long s_tickMutationVersion;
        private static long s_durationMutationVersion;
        private ushort _virtualDuration;
        private int _virtualTick;

        /// <summary>
        /// Monotonic version bumped whenever any EventData's VirtualTick changes.
        /// Lets TrackData.Events and TracksList.Events skip O(N) sortedness scans
        /// during read-only playback frames while still self-healing on in-place edits.
        /// </summary>
        public static long TickMutationVersion => System.Threading.Volatile.Read(ref s_tickMutationVersion);

        /// <summary>
        /// Monotonic version bumped whenever any EventData's VirtualDuration changes.
        /// </summary>
        public static long DurationMutationVersion => System.Threading.Volatile.Read(ref s_durationMutationVersion);

        public ushort VirtualDuration
        {
            get => _virtualDuration;
            set
            {
                if (_virtualDuration != value)
                {
                    _virtualDuration = value;
                    System.Threading.Interlocked.Increment(ref s_durationMutationVersion);
                }
            }
        }

        public int VirtualTick
        {
            get => _virtualTick;
            set
            {
                if (_virtualTick != value)
                {
                    _virtualTick = value;
                    System.Threading.Interlocked.Increment(ref s_tickMutationVersion);
                }
            }
        }

        public object Clone()
        {
            return MemberwiseClone();
        }
    }
}
