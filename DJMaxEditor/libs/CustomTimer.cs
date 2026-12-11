using System.Diagnostics;

namespace DJMaxEditor
{
    public sealed class CustomTimer
    {
        private readonly Stopwatch _stopwatch;

        public long StartupTime { get; private set; }

        public CustomTimer()
        {
            _stopwatch = Stopwatch.StartNew();
            StartupTime = Stopwatch.GetTimestamp();
        }

        public void Reset()
        {
            _stopwatch.Restart();
            StartupTime = Stopwatch.GetTimestamp();
        }

        public uint GetMsTime_u()
        {
            return (uint)_stopwatch.ElapsedMilliseconds;
        }

        public long GetMsTime()
        {
            return _stopwatch.ElapsedMilliseconds;
        }

        public double GetMsTimePrecise()
        {
            return _stopwatch.Elapsed.TotalMilliseconds;
        }

        public uint GetTimeIntervalue_u(uint cur, uint prev)
        {
            if (prev <= cur)
            {
                return cur - prev;
            }
            return (uint)(cur + 4294967296UL - prev);
        }

        public long GetTimeIntervalue(long cur, long prev)
        {
            return cur >= prev ? cur - prev : 0L;
        }

        public double GetTimeIntervaluePrecise(double cur, double prev)
        {
            return cur >= prev ? cur - prev : 0.0;
        }
    }
}
