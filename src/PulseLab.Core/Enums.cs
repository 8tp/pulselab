namespace PulseLab.Core;

/// <summary>How a report got its time. The numbers are part of the trace format.</summary>
public enum StampKind : byte
{
    /// <summary>The clock was read for this report alone, first thing in the WM_INPUT handler.</summary>
    Own = 0,

    /// <summary>The report waited in the queue. The clock was read once for the whole batch.</summary>
    Shared = 1,
}

/// <summary>Which Windows input path produced a report. The numbers are part of the trace format.</summary>
public enum InputSource : byte
{
    Mouse = 0,
}

/// <summary>Reasons to be careful with a run.</summary>
[Flags]
public enum RunIssue : ushort
{
    None = 0,

    /// <summary>PulseLab's own buffer was full.</summary>
    ReportsLost = 1 << 0,
    SecondMouse = 1 << 1,
    TooFewReports = 1 << 2,
    ManyQueued = 1 << 3,

    /// <summary>No rate that USB allows fits the reports, so the measured one is used.</summary>
    UnusualRate = 1 << 4,
    NoPeriod = 1 << 5,

    /// <summary>The mouse reported at another rate than the one it was set to.</summary>
    OtherRate = 1 << 6,

    /// <summary>The hand moved too slowly to fill every report.</summary>
    SlowHand = 1 << 7,

    /// <summary>The mouse rested, or sent nothing, for most of the recording.</summary>
    LittleMovement = 1 << 8,

    /// <summary>The USB port allows a much higher rate than the mouse sent, and nobody said which rate it is set to.</summary>
    BelowPortRate = 1 << 9,
}

public enum TraceEventKind : byte
{
    Mouse = 0,
}
