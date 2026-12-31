namespace PulseLab.Core;

public enum SyntheticProfile
{
    /// <summary>Every report arrives exactly one period after the previous one.</summary>
    Steady,

    /// <summary>Gaussian timing jitter around the period, no queue.</summary>
    Jittery,

    /// <summary>Regular batches: most reports of a batch come out of the queue together.</summary>
    Bursty,

    /// <summary>Every hundredth slot loses three reports, so every hundredth report comes three periods late.</summary>
    Dropping,
}

/// <summary>
/// Deterministic synthetic mouse traces. For unit tests and for trying the command line without a mouse.
/// </summary>
public static class SyntheticTrace
{
    public const long DefaultQpcFrequency = 10_000_000;

    public static IReadOnlyList<InputEvent> GenerateMouse(
        double rateHz = 1000,
        double seconds = 10,
        SyntheticProfile profile = SyntheticProfile.Steady,
        int seed = 12345,
        long qpcFrequency = DefaultQpcFrequency,
        int deviceId = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rateHz);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(qpcFrequency);

        double exactPeriodTicks = qpcFrequency / rateHz;
        long periodTicks = Math.Max(1, (long)Math.Round(exactPeriodTicks));
        int slots = (int)Math.Round(seconds * rateHz);
        var events = new List<InputEvent>(slots);
        var rng = new Random(seed);
        long t = Math.Max(1, qpcFrequency); // start one second after the origin
        int batch = 0;

        for (int slot = 0; slot < slots; slot++)
        {
            switch (profile)
            {
                case SyntheticProfile.Steady:
                    events.Add(Event(t, deviceId, batch++, index: 0, size: 1, StampKind.Own));
                    t += periodTicks;
                    break;

                case SyntheticProfile.Jittery:
                {
                    events.Add(Event(t, deviceId, batch++, index: 0, size: 1, StampKind.Own));
                    double gauss = NextGaussian(rng);
                    double factor = Math.Clamp(1.0 + (gauss * 0.08), 0.5, 2.0);
                    t += Math.Max(1, (long)Math.Round(exactPeriodTicks * factor));
                    break;
                }

                case SyntheticProfile.Bursty:
                {
                    const int BurstEvery = 50;
                    const int Backlog = 5;
                    if (slot % BurstEvery == 0)
                    {
                        // Triggering report gets its own timestamp; the backlog shares one time.
                        events.Add(Event(t, deviceId, batch++, index: 0, size: (byte)Backlog, StampKind.Own));
                        long queueTicks = t + periodTicks;
                        for (int k = 1; k < Backlog; k++)
                        {
                            events.Add(Event(queueTicks, deviceId, batch, index: (byte)k, size: (byte)Backlog, StampKind.Shared));
                        }

                        batch++;
                        t += periodTicks * (Backlog + 1);
                    }
                    else
                    {
                        events.Add(Event(t, deviceId, batch++, index: 0, size: 1, StampKind.Own));
                        t += periodTicks;
                    }

                    break;
                }

                case SyntheticProfile.Dropping:
                {
                    if (slot % 100 is 97 or 98 or 99)
                    {
                        t += periodTicks;
                        continue;
                    }

                    events.Add(Event(t, deviceId, batch++, index: 0, size: 1, StampKind.Own));
                    t += periodTicks;
                    break;
                }

                default:
                    throw new ArgumentOutOfRangeException(nameof(profile));
            }
        }

        return events;
    }

    private static InputEvent Event(long ticks, int deviceId, int batch, byte index, byte size, StampKind kind) =>
        new(
            ticks,
            deviceId,
            Dx: 7,
            Dy: 3,
            Buttons: 0,
            kind,
            InputSource.Mouse,
            batch,
            index,
            size);

    private static double NextGaussian(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble();
        double u2 = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
