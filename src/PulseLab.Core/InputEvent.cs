namespace PulseLab.Core;

/// <summary>
/// One raw input report as Windows handed it to us. <see cref="Ticks"/> is always a
/// QueryPerformanceCounter value; <see cref="Stamp"/> records how it was taken.
/// </summary>
public readonly record struct InputEvent(
    long Ticks,
    int DeviceId,
    int Dx,
    int Dy,
    ushort Buttons,
    StampKind Stamp,
    InputSource Source,
    int Batch,
    byte BatchPlace,
    byte BatchLength,
    short WheelDelta = 0,
    uint RawButtons = 0)
{
    /// <summary>RAWMOUSE button flag bits (usButtonFlags).</summary>
    public const ushort LeftDown = 0x0001;
    public const ushort LeftUp = 0x0002;
    public const ushort RightDown = 0x0004;
    public const ushort RightUp = 0x0008;
    public const ushort MiddleDown = 0x0010;
    public const ushort MiddleUp = 0x0020;
    public const ushort Button4Down = 0x0040;
    public const ushort Button4Up = 0x0080;
    public const ushort Button5Down = 0x0100;
    public const ushort Button5Up = 0x0200;
    public const ushort Wheel = 0x0400;
    public const ushort HorizontalWheel = 0x0800;

    /// <summary>True when the timestamp belongs to this report alone.</summary>
    public bool HasOwnStamp => Source == InputSource.Mouse && Stamp == StampKind.Own;

    public bool Moved => Dx != 0 || Dy != 0;
}
