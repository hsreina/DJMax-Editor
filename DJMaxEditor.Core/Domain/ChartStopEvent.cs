using System;

namespace DJMaxEditor.DJMax
{
    /// <summary>
    /// Represents a chart scroll/clock freeze gimmick (classic BMS <c>#STOPxx</c> / channel
    /// <c>09</c>, or EZ2ON EZFF <c>StopTime</c> events). During playback the chart tick freezes
    /// at <see cref="VirtualTick"/> while wall-clock time advances by the stop's duration.
    /// </summary>
    public sealed class ChartStopEvent
    {
        public ChartStopEvent()
        {
        }

        public ChartStopEvent(int virtualTick, double durationNativeTicks, double durationSecondsOverride = 0.0)
        {
            VirtualTick = Math.Max(0, virtualTick);
            DurationNativeTicks = durationNativeTicks > 0.0 && !double.IsNaN(durationNativeTicks) && !double.IsInfinity(durationNativeTicks)
                ? durationNativeTicks
                : 0.0;
            DurationSecondsOverride = durationSecondsOverride > 0.0 && !double.IsNaN(durationSecondsOverride) && !double.IsInfinity(durationSecondsOverride)
                ? durationSecondsOverride
                : 0.0;
        }

        /// <summary>Chart position in virtual ticks (6 virtual ticks per native tick).</summary>
        public int VirtualTick { get; set; }

        /// <summary>Native chart tick (48 ticks per quarter note; 192 ticks per 4/4 measure).</summary>
        public int Tick => VirtualTick / EventData.VirtualTickSize;

        /// <summary>
        /// Beat-relative stop duration in native ticks (1/192 of a standard 4/4 measure,
        /// matching classic BMS <c>#STOP</c> units 1:1).
        /// </summary>
        public double DurationNativeTicks { get; set; }

        /// <summary>
        /// Optional fixed wall-clock duration in seconds (used by formats like EZFF
        /// <c>StopTime</c> that author stops in seconds instead of beat-relative ticks).
        /// When positive, takes precedence over <see cref="DurationNativeTicks"/>.
        /// </summary>
        public double DurationSecondsOverride { get; set; }

        public bool HasPositiveDuration =>
            DurationSecondsOverride > 0.0 || DurationNativeTicks > 0.0;

        /// <summary>Resolves the stop's wall-clock duration in milliseconds at the active BPM.</summary>
        public double ResolveDurationMs(double bpmAtStop)
        {
            if (DurationSecondsOverride > 0.0 &&
                !double.IsNaN(DurationSecondsOverride) &&
                !double.IsInfinity(DurationSecondsOverride))
            {
                return DurationSecondsOverride * 1000.0;
            }

            if (DurationNativeTicks <= 0.0 ||
                double.IsNaN(DurationNativeTicks) ||
                double.IsInfinity(DurationNativeTicks))
            {
                return 0.0;
            }

            double safeBpm = bpmAtStop > 0.0 && !double.IsNaN(bpmAtStop) && !double.IsInfinity(bpmAtStop)
                ? Math.Max(1.0, bpmAtStop)
                : 120.0;
            return DurationNativeTicks * (60000.0 / (safeBpm * 48.0));
        }

        /// <summary>
        /// Converts this stop to classic BMS <c>#STOP</c> units (1/192 of a standard 4/4 measure)
        /// using the active BPM when only a wall-clock second duration is stored.
        /// </summary>
        public double ResolveBmsStopUnits(double bpmAtStop)
        {
            if (DurationNativeTicks > 0.0 &&
                !double.IsNaN(DurationNativeTicks) &&
                !double.IsInfinity(DurationNativeTicks))
            {
                return DurationNativeTicks;
            }

            if (DurationSecondsOverride <= 0.0 ||
                double.IsNaN(DurationSecondsOverride) ||
                double.IsInfinity(DurationSecondsOverride))
            {
                return 0.0;
            }

            double safeBpm = bpmAtStop > 0.0 && !double.IsNaN(bpmAtStop) && !double.IsInfinity(bpmAtStop)
                ? Math.Max(1.0, bpmAtStop)
                : 120.0;
            return DurationSecondsOverride * (safeBpm / 60.0) * 48.0;
        }
    }
}
