namespace PulseLab.Core;

public enum LabMode { Free, Clicks, Holds, Doubles, Slow, Fast }
public enum WheelAxis { Vertical, Horizontal }
public enum ButtonEdge { Down, Up, DuplicateDown, OrphanUp, Conflicting }

/// <summary>One isolated attempt. Wheel directions follow RAWMOUSE (+ up/right).</summary>
public sealed record LabPlan(LabMode Mode = LabMode.Free, int Button = 1,
    WheelAxis Axis = WheelAxis.Vertical, int Direction = 1)
{
    public bool IsWheel => Mode is LabMode.Slow or LabMode.Fast;
    public int Seconds => Mode switch
    {
        LabMode.Clicks => 35, LabMode.Holds => 20, LabMode.Doubles => 15,
        LabMode.Slow => 10, LabMode.Fast => 5, _ => 0,
    };
    public int Goal => Mode switch
    {
        LabMode.Clicks => 30, LabMode.Holds or LabMode.Doubles => 5,
        LabMode.Slow => 10, LabMode.Fast => 20, _ => 0,
    };
}

public sealed record LabReport(int Number, double? AtMs, StampKind Stamp, int Batch, byte BatchLength, byte BatchPlace, ushort Flags,
    uint RawButtons, short WheelDelta, int HeldMask, bool Simultaneous);
public sealed record ButtonTransition(int Report, int Button, ButtonEdge Edge, double? HoldMs,
    double? ReleaseToPressMs, bool Candidate, bool PossibleInterruption);
public sealed record ButtonResult(int Button, int Presses, int Releases, int Completed, int LongHolds,
    int DoublePairs, int Candidates, int PossibleInterruptions, int OrderErrors, bool Incomplete);
public sealed record WheelPoint(int Report, short Delta, double NetSteps, bool Reversal, bool Opposite, double? IntervalMs);
public sealed record WheelResult(WheelAxis Axis, IReadOnlyList<WheelPoint> Points, double NetSteps,
    double TravelSteps, int Reversals, int Opposite, int ZeroDeltas, double? ReportsPerSecond, double? LongestGapMs,
    IReadOnlyList<int> TimedReportsBySecond);
public sealed record LabResult(LabPlan Plan, int DeviceId, double Seconds, int Dropped, int UnknownTiming,
    int AmbiguousWheelReports, IReadOnlyList<LabReport> Reports, IReadOnlyList<ButtonTransition> Transitions,
    IReadOnlyList<ButtonResult> Buttons, WheelResult Vertical, WheelResult Horizontal)
{
    public int QueueErrors { get; init; }
    public int DamagedReports { get; init; }
    public bool? BelowGoal => Reached is double reached ? reached < Plan.Goal : null;
    public ScoreResult? Score => Scoring.Buttons(this);
    public bool? NoTravel => Plan.IsWheel ? (Plan.Axis == WheelAxis.Vertical ? Vertical : Horizontal).TravelSteps == 0 : null;

    /// <summary>Clicks beyond the goal. A switch that bounces makes them, and they can hide clicks that were missed.</summary>
    public int Extra => Plan.Mode == LabMode.Clicks ? Math.Max(0, Buttons[Plan.Button - 1].Completed - Plan.Goal) : 0;

    /// <summary>Progress without the wheel steps that were taken back.</summary>
    public double? Reached => !Plan.IsWheel ? Progress
        : Math.Max(0, (Plan.Axis == WheelAxis.Vertical ? Vertical : Horizontal).NetSteps * Plan.Direction);

    public double? Progress => Plan.Mode switch
    {
        LabMode.Clicks => Buttons[Plan.Button - 1].Completed,
        LabMode.Holds => Buttons[Plan.Button - 1].LongHolds,
        LabMode.Doubles => Buttons[Plan.Button - 1].DoublePairs,
        LabMode.Slow or LabMode.Fast => ((Plan.Axis == WheelAxis.Vertical ? Vertical : Horizontal)
            .Points.Sum(p => Math.Max(0, p.Delta * Plan.Direction))) / 120.0,
        _ => null,
    };
}

/// <summary>
/// Record in arrival order. Keep only transitions, wheel reports and raw-state changes.
/// Even motion-only neighbors can invalidate a shared timestamp. Analysis runs off the capture thread.
/// </summary>
public sealed class LabRecorder(int deviceId, long frequency, long startTicks, long? endTicks = null)
{
    public const int Capacity = 32_768;
    private readonly object _gate = new();
    private readonly List<(InputEvent Event, bool Shared)> _events = [];
    private int _device = deviceId;
    private uint _raw;
    private long? _last;
    private readonly Dictionary<int, long> _beforeLock = [];
    private int _dropped;
    private int _revision;

    public int Revision { get { lock (_gate) return _revision; } }

    public void Add(InputEvent e)
    {
        if (e.Source != InputSource.Mouse || e.Ticks < startTicks || e.Ticks >= endTicks) return;
        lock (_gate)
        {
            if (_device < 0)
            {
                if (e.Buttons == 0 && e.RawButtons == 0 && e.WheelDelta == 0)
                {
                    _beforeLock[e.DeviceId] = e.Ticks;
                    return;
                }
                _device = e.DeviceId;
                if (_beforeLock.TryGetValue(_device, out long last)) _last = last;
            }
            if (e.DeviceId != _device) return;
            bool shared = e.Ticks <= _last;
            if (shared && _events.Count > 0 && _events[^1].Event.Ticks == _last && !_events[^1].Shared)
            {
                _events[^1] = (_events[^1].Event, true);
                _revision++;
            }
            _last = e.Ticks;
            if (e.Buttons == 0 && e.RawButtons == _raw && e.WheelDelta == 0) return;
            _raw = e.RawButtons;
            _revision++;
            if (_events.Count == Capacity) { _dropped++; return; }
            _events.Add((e, shared));
        }
    }

    public LabResult Snapshot(long nowTicks, LabPlan plan)
    {
        (InputEvent Event, bool Shared)[] events;
        int device, dropped;
        lock (_gate) { events = [.. _events]; device = _device; dropped = _dropped; }
        double seconds = Math.Max(0, Math.Min(endTicks ?? nowTicks, nowTicks) - startTicks) / (double)frequency;
        return ButtonLab.Analyze(events, device, frequency, startTicks, seconds, plan, dropped);
    }
}

public static class ButtonLab
{
    public const int CandidateMs = 15;
    public const int InterruptionMs = 250;
    public const int DoubleMs = 500;
    public const int HoldMs = 2000;

    public static LabResult Replay(TraceData trace, int deviceId)
    {
        if (trace.QpcFrequency <= 0 || deviceId < 0) throw new ArgumentException("Invalid clock or device.");
        long start = trace.Events.Count == 0 ? 0 : trace.Events.Min(e => e.Ticks);
        var recorder = new LabRecorder(deviceId, trace.QpcFrequency, start);
        foreach (var e in trace.Events) recorder.Add(e);
        long duration = trace.CaptureDurationTicks > 0 ? trace.CaptureDurationTicks :
            trace.Events.Count == 0 ? 0 : trace.Events[^1].Ticks - start;
        return recorder.Snapshot(start + duration, new()) with
        {
            QueueErrors = trace.QueueErrors, DamagedReports = trace.DamagedReports,
        };
    }

    internal static LabResult Analyze((InputEvent Event, bool Shared)[] events, int device, long frequency, long origin,
        double seconds, LabPlan plan, int dropped)
    {
        if (frequency <= 0 || plan.Button is < 1 or > 5 || plan.Direction is not (-1 or 1))
            throw new ArgumentException("Invalid clock, button or direction.");
        var buttons = Enumerable.Range(1, 5).Select(i => new ButtonState(i)).ToArray();
        var reports = new List<LabReport>();
        var transitions = new List<ButtonTransition>();
        int bins = plan.IsWheel ? plan.Seconds : 0;
        var vertical = new WheelState(WheelAxis.Vertical, bins);
        var horizontal = new WheelState(WheelAxis.Horizontal, bins);
        int ambiguous = 0;
        foreach (var (e, shared) in events)
        {
            int number = reports.Count + 1;
            long? tick = !shared && e.HasOwnStamp && e.BatchLength == 1 && e.BatchPlace == 0 ? e.Ticks : null;
            int held = 0;
            for (int i = 0; i < 5; i++)
            {
                int flags = (e.Buttons >> (2 * i)) & 3;
                if (flags != 0)
                    transitions.Add(buttons[i].Apply(number, flags, tick, frequency, plan.Mode == LabMode.Holds && plan.Button == i + 1));
                if (buttons[i].Held) held |= 1 << i;
            }
            reports.Add(new(number, (tick - origin) * 1000.0 / frequency, e.Stamp,
                e.Batch, e.BatchLength, e.BatchPlace, e.Buttons, e.RawButtons, e.WheelDelta, held, (e.Buttons & (e.Buttons - 1)) != 0));
            switch (e.Buttons & (InputEvent.Wheel | InputEvent.HorizontalWheel))
            {
                case InputEvent.Wheel: vertical.Add(number, e.WheelDelta, tick, frequency, plan, reports[^1].AtMs); break;
                case InputEvent.HorizontalWheel: horizontal.Add(number, e.WheelDelta, tick, frequency, plan, reports[^1].AtMs); break;
                default:
                    // There is just one buttonData word. Never count it on two axes.
                    if (e.WheelDelta != 0 || (e.Buttons & InputEvent.Wheel) != 0) ambiguous++;
                    break;
            }
        }
        return new(plan, device, seconds, dropped, reports.Count(r => !r.AtMs.HasValue), ambiguous, reports,
            transitions, buttons.Select(b => b.Result()).ToArray(), vertical.Result(seconds), horizontal.Result(seconds));
    }

    private static double? Gap(long? start, long? end, long frequency) =>
        end > start ? (end - start) * 1000.0 / frequency : null;

    private sealed class ButtonState(int id)
    {
        public bool Held { get; private set; }
        private long? _down, _up;
        private int _presses, _releases, _completed, _long, _pairs, _candidates, _interruptions, _errors;
        private bool _pendingPair, _second;

        public ButtonTransition Apply(int report, int flags, long? tick, long frequency, bool holds)
        {
            if (flags == 3 || (flags == 1) == Held)
            {
                _errors++;
                _up = _down = null;
                _pendingPair = _second = false;
                Held = flags == 1;
                return new(report, id, flags switch { 3 => ButtonEdge.Conflicting, 1 => ButtonEdge.DuplicateDown,
                    _ => ButtonEdge.OrphanUp }, null, null, false, false);
            }
            Held = flags == 1;
            if (Held)
            {
                _presses++;
                double? gap = Gap(_up, tick, frequency);
                bool candidate = gap < CandidateMs;
                bool interrupted = holds && gap < InterruptionMs;
                if (candidate) _candidates++;
                if (interrupted) _interruptions++;
                _second = _pendingPair && gap <= DoubleMs;
                _down = tick;
                return new(report, id, ButtonEdge.Down, null, gap, candidate, interrupted);
            }
            _releases++;
            _completed++;
            double? duration = Gap(_down, tick, frequency);
            if (duration >= HoldMs) _long++;
            if (_second) _pairs++;
            _pendingPair = !_second;
            _up = tick;
            return new(report, id, ButtonEdge.Up, duration, null, false, false);
        }

        public ButtonResult Result() => new(id, _presses, _releases, _completed, _long, _pairs, _candidates,
            _interruptions, _errors, Held);
    }

    private sealed class WheelState(WheelAxis axis, int bins)
    {
        private readonly List<WheelPoint> _points = [];
        private readonly int[] _timed = new int[bins];
        private int _sign, _reversals, _opposite, _zero;
        private long _net, _travel;
        private long? _previous;
        private double? _maxGap;

        public void Add(int report, short delta, long? tick, long frequency, LabPlan plan, double? atMs)
        {
            if (atMs is >= 0 && atMs < _timed.Length * 1000) _timed[(int)(atMs / 1000)]++;
            int sign = Math.Sign(delta);
            bool reversal = sign != 0 && _sign != 0 && sign != _sign;
            bool opposite = plan.IsWheel && axis == plan.Axis && sign == -plan.Direction;
            if (sign == 0) _zero++;
            else _sign = sign;
            if (reversal) _reversals++;
            if (opposite) _opposite++;
            _net += delta;
            _travel += Math.Abs((int)delta);
            double? gap = Gap(_previous, tick, frequency);
            if (gap > (_maxGap ?? 0)) _maxGap = gap;
            _previous = tick;
            _points.Add(new(report, delta, _net / 120.0, reversal, opposite, gap));
        }

        public WheelResult Result(double seconds) => new(axis, _points, _net / 120.0, _travel / 120.0,
            _reversals, _opposite, _zero, seconds > 0 ? _points.Count / seconds : null, _maxGap, _timed);
    }
}
