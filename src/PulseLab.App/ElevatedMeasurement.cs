using PulseLab.Core;
using PulseLab.Windows.System;

namespace PulseLab.App;

/// <summary>The two measurements that need administrator rights. The elevated process measures, this one shows and saves.</summary>
internal static class ElevatedMeasurement
{
    public const string Usb = "--measure-usb", Drivers = "--measure-drivers";
    private const int Seconds = 10;

    /// <summary>The prompt closes itself after two minutes.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    /// <param name="selection">Which mouse, as a hash of its path. Null for all.</param>
    public static Task<HelperReply<UsbTimingReport>> UsbAsync(string? selection) =>
        HelperPipe.RunAsync<UsbTimingReport>($"{Usb} {selection ?? "all"}", Limit);

    public static Task<HelperReply<InterruptReport>> DriversAsync() => HelperPipe.RunAsync<InterruptReport>(Drivers, Limit);

    /// <summary>The elevated side.</summary>
    public static int Run(string[] args)
    {
        if (HelperPipe.TakeReply(ref args) is not { } id) return 2;
        if (!AffinityService.IsElevated()) return 5;
        return args switch
        {
            [Drivers] => HelperPipe.Answer(id, () =>
            {
                var result = InterruptProbe.Measure(Seconds);
                int code = result.Success && result.Report != null ? 0 : result.ExitCode == 0 ? 1 : result.ExitCode;
                return new HelperReply<InterruptReport>(code, result.Report, result.Error);
            }),
            [Usb, "all"] => HelperPipe.Answer(id, () => Measure(null)),
            [Usb, var selection] when selection.Length == 64 && selection.All(Uri.IsHexDigit) => HelperPipe.Answer(id, () => Measure(selection)),
            _ => 2,
        };

        static HelperReply<UsbTimingReport> Measure(string? selection) => new(0, UsbTimingProbe.Measure(Seconds, selection: selection), null);
    }
}
