using static PulseLab.Core.InterruptAnalysis;

namespace PulseLab.Core;

/// <summary>Render stored findings from report fields without parsing English prose or changing JSON exports.</summary>
public static class InterruptText
{
    /// <summary>Lost events. A lost buffer held many of them, so buffers are named on their own.</summary>
    public static string Lost(long events, long buffers) => events.ToString("#,0", Loc.CurrentCulture)
        + (buffers > 0 ? $" ({Loc.T("irq.buffers", buffers.ToString("#,0", Loc.CurrentCulture))})" : "");

    public static IEnumerable<InterruptFinding> Findings(InterruptReport report)
    {
        if (Loc.CurrentCode == Loc.EnglishCode) return report.Findings;
        var high = new Queue<InterruptDriverStat>(report.Drivers.Where(d => AboveThresholds(d, report.UsbStackDriversSeen)));
        string Format(FormattableString value) => value.ToString(Loc.CurrentCulture);
        string DriverStats(InterruptDriverStat d) =>
            Format($"{d.TotalMs:0.0} ms · {d.ShareOfTotal * 100:0.0}% · {Loc.T("irq.events")} {d.DpcCount + d.IsrCount:N0} · max {d.MaxMs:0.000} ms");

        InterruptFinding Translate(InterruptFinding item)
        {
            InterruptFinding Text(string title, string detail) => item with { Title = title, Detail = detail };
            return item.Id switch
            {
                "no-events" => Text(Loc.T("irq.events") + " · 0", Loc.T("irq.repeat")),
                "top-driver" when report.Drivers.FirstOrDefault() is { } d =>
                    Text(Loc.T("irq.top") + " · " + d.Driver, DriverStats(d)),
                "busy-driver" when item.Level == InterruptFindingLevel.Ok => Text(Loc.T("irq.below"),
                    Format($"DPC/ISR ≥ {BusyDriverMinMs:0.#} ms · ≥ {BusyDriverMinShare * 100:0}%")),
                "busy-driver" when high.TryDequeue(out var d) =>
                    Text(Loc.T("irq.high") + " · " + d.Driver, DriverStats(d) + " · " + Loc.T("irq.context")),
                "slow-event" when report.Slowest.FirstOrDefault() is { } worst =>
                    Text(Format($"{Loc.T("irq.maximum")} · {worst.Kind.ToString().ToUpperInvariant()} {worst.ElapsedMs:0.000} ms"),
                        Format($"{worst.Driver} · CPU {worst.Cpu} · {FormatRoutine(worst.Routine)} · {Loc.T("irq.context")}")),
                "usb-stack" => Text("USB · " + string.Join(", ", report.UsbStackDriversSeen.Take(4)),
                    report.UsbStackMs is double ms ? Format($"{ms:0.0} ms · {100 * ms / Math.Max(0.0001, report.TotalMs):0.0}% DPC/ISR") : item.Detail),
                "no-usb-stack" => Text(Loc.T("irq.noUsb"), Loc.T("irq.repeat")),
                "events-lost" => Text(Loc.T("irq.lost") + " · " + Lost(report.EventsLost, report.BuffersLost), Loc.T("irq.partial")),
                "sample-cap" => Text(Loc.T("irq.limit"), Loc.T("irq.partial")),
                "heavy-load" when report.DurationSeconds > 0 => Text(
                    Format($"{Loc.T("irq.core")} · {report.TotalMs / (10 * report.DurationSeconds):0.0}%"),
                    Format($"DPC {report.TotalDpcMs:0.0} ms · ISR {report.TotalIsrMs:0.0} ms · {report.DurationSeconds:0.0} s")),
                _ => item,
            };
        }

        return report.Findings.Select(Translate).ToList();
    }
}
