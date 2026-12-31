using System.Text.RegularExpressions;
using PulseLab.Core;
using PulseLab.Windows.Devices;
using PulseLab.Windows.System;

namespace PulseLab.App;

/// <summary>A mouse as Windows lists it. A gaming mouse is often listed more than once.</summary>
/// <param name="Node">Its place in the USB tree, or null when it is not on USB.</param>
/// <param name="PollingHz">How often Windows asks it for data. The rate set on the mouse can be lower.</param>
internal sealed record ListedMouse(MouseDeviceInfo Device, string? Node, string? Identity, string Name, int? PollingHz)
{
    /// <summary>Both can be parts of one mouse.</summary>
    public bool SameDevice(ListedMouse other) => Node == null ? Device.RawPath == other.Device.RawPath : Node == other.Node;
}

/// <summary>The USB tree and the mice in it, read at one moment.</summary>
internal sealed partial record UsbNow(IReadOnlyList<UsbChainNode> Roots, IReadOnlyList<ListedMouse> Mice)
{
    public static UsbNow Read()
    {
        var roots = UsbChain.Read();
        var mice = MouseDevices.Enumerate().Select(device =>
        {
            string? id = UsbChain.NodeId(device);
            var node = UsbChain.PathTo(roots, id) is [.., var last] ? last : null;
            string name = node?.Name ?? UsbMapProbe.Describe(device).HidProduct ?? device.DisplayName;
            return new ListedMouse(device, node?.Id ?? id, UsbMapProbe.Identify(device).Identity, name, node?.PollingHz);
        }).ToList();
        var twice = mice.GroupBy(m => m.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return new(roots, [.. mice.Select(m => twice.Contains(m.Name) ? m with { Name = $"{m.Name} ({Part(m.Device)})" } : m)]);
    }

    /// <summary>The mouse chosen in an earlier session. Fast, because it leaves out names and places.</summary>
    public static ListedMouse? Remembered(string? identity) => identity == null ? null
        : MouseDevices.Enumerate().Where(d => UsbMapProbe.Identify(d).Identity == identity).Select(d => new ListedMouse(d, null, identity, "", null)).FirstOrDefault();

    /// <summary>The same mouse in this reading, also after it was plugged in again.</summary>
    public ListedMouse? Find(ListedMouse mouse) => Mice.FirstOrDefault(m => m.Device.RawPath == mouse.Device.RawPath)
        ?? Mice.FirstOrDefault(m => m.Identity != null && m.Identity == mouse.Identity);

    /// <summary>With one mouse there is nothing to find out. A gaming keyboard often counts as a mouse too.</summary>
    public ListedMouse? Only
    {
        get
        {
            if (Mice.Count == 1) return Mice[0];
            var nodes = Mice.Select(m => WayTo(m)).Where(way => way.Count > 0).Select(way => way[^1]).DistinctBy(n => n.Id).ToList();
            if (nodes.Count > 1) nodes.RemoveAll(n => n.Look != UsbLook.Mouse);
            return nodes.Count == 1 ? Mice.First(m => m.Node == nodes[0].Id) : null;
        }
    }

    public IReadOnlyList<UsbChainNode> WayTo(ListedMouse? mouse) => UsbChain.PathTo(Roots, mouse?.Node);

    private static string Part(MouseDeviceInfo device) => InterfaceNumber().Match(device.RawPath) is { Success: true } match ? match.Value.ToUpperInvariant() : "#" + device.Index;

    [GeneratedRegex("MI_[0-9A-F]{2}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InterfaceNumber();
}
