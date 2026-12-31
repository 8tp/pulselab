using System.Text.RegularExpressions;
using PulseLab.Core;
using PulseLab.Windows.Devices;

namespace PulseLab.Windows.System;

/// <summary>How a USB controller reaches the CPU. Unknown when the PCI tree does not say.</summary>
public enum UsbAttach { Unknown, Cpu, Chipset }

public enum UsbAdviceKind
{
    /// <summary>At least one hub sits between the mouse and the PC.</summary>
    Hub,
    /// <summary>The mouse goes through the chipset and a port on a CPU controller is free.</summary>
    CpuPort,
    /// <summary>The same, but every such port is taken.</summary>
    CpuPortBusy,
    /// <summary>Audio or video devices use the same controller, and another controller has room.</summary>
    Shared,
    /// <summary>None of the above.</summary>
    Good,
}

public sealed class UsbAdvice(UsbAdviceKind kind, params UsbChainNode[] nodes)
{
    public UsbAdviceKind Kind => kind;

    /// <summary>The hub or the devices the advice is about.</summary>
    public IReadOnlyList<UsbChainNode> Nodes => nodes;

    public string About => string.Join(", ", nodes.Select(n => n.Name).Distinct());
}

/// <summary>What a device is, for its picture.</summary>
public enum UsbLook { Other, Mouse, Keyboard, Audio, Camera, Storage, Key, Radio, Gamepad, Printer }

/// <summary>A PCI function and where it sits.</summary>
internal readonly record struct PciStep(ushort Vendor, ushort Product, uint Bus, uint Device);

/// <summary>A controller, hub or device. Root hubs are part of their controller and interfaces part of their device.</summary>
public sealed class UsbChainNode
{
    public required UsbNode Source { get; init; }
    public UsbNodeKind Kind => Source.Kind;
    public string Id => Source.Id;
    public string Name => Source.Name;

    /// <summary>For controllers.</summary>
    public UsbAttach Attach { get; init; }

    /// <summary>Empty ports a mouse could use, as the hub reports them. Null when it did not answer.</summary>
    public int? FreePorts { get; init; }

    /// <summary>The device has an audio or video function.</summary>
    public bool Streams { get; init; }

    /// <summary>How often Windows asks a mouse, keyboard or other HID device for data. Other devices use the same field for status messages.</summary>
    public int? PollingHz => Kind == UsbNodeKind.Device && Self(Source).Any(n => n.Class.Equals("HIDClass", StringComparison.OrdinalIgnoreCase)) ? Source.PollingHz : null;

    public List<UsbChainNode> Children { get; } = [];

    public UsbLook Look => UsbChain.LookOf(Source);

    /// <summary>True when <paramref name="id"/> is this node or one of its interfaces.</summary>
    internal bool Owns(string id) => Kind == UsbNodeKind.Device && Self(Source).Any(n => n.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    internal static IEnumerable<UsbNode> Self(UsbNode node) => node.Children.SelectMany(Self).Prepend(node);
}

/// <summary>The USB tree as a person would draw it: CPU, chipset, controller, hubs, devices. Read-only.</summary>
public static partial class UsbChain
{
    /// <summary>Intel controllers in the same position as a chipset's, on processors that have no separate chipset.</summary>
    private static readonly HashSet<ushort> IntelWithoutChipset =
        [0x0f35, 0x22b5, 0x31a8, 0x464e, 0x4b7d, 0x4d7d, 0x4ded, 0x5aa8, 0x777d, 0x7e7d, 0xa87d, 0xd37d, 0xe37d, 0xe47d];

    public static IReadOnlyList<UsbChainNode> Read() => Build(UsbMapProbe.Enumerate(),
        id => AttachOf(UsbMapProbe.PciPath(id)), UsbPortProbe.FreePorts);

    /// <summary>The USB node that a mouse belongs to, or null when it is not on USB.</summary>
    public static string? NodeId(MouseDeviceInfo mouse) => UsbMapProbe.UsbParent(mouse);

    /// <summary>The way in words, for a saved run: the CPU, the chipset, the controller, then each hub.</summary>
    public static IReadOnlyList<string>? Route(IReadOnlyList<UsbChainNode> way)
    {
        if (way.Count == 0) return null;
        var stops = way.Take(way.Count - 1).Select(n => n.Kind == UsbNodeKind.Controller ? ShortName(n.Name) : n.Name);
        return way[0].Attach switch
        {
            UsbAttach.Cpu => ["CPU", .. stops],
            UsbAttach.Chipset => ["CPU", ResultText.Chipset, .. stops],
            _ => [.. stops],
        };
    }

    public static string ShortName(string name)
    {
        string text = Tail().Replace(name.Replace("(R)", "").Replace("(TM)", ""), "").Trim();
        return text.Length > 0 ? text : name;
    }

    [GeneratedRegex(@"[\s-]+(eXtensible|xHCI|Host)\b.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Tail();

    internal static IReadOnlyList<UsbChainNode> Build(IEnumerable<UsbNode> roots, Func<string, UsbAttach> attach, Func<string, int?> freePorts)
    {
        UsbChainNode Convert(UsbNode node)
        {
            if (node.Kind is UsbNodeKind.Device or UsbNodeKind.Interface)
                return new() { Source = node, Streams = UsbChainNode.Self(node).Any(n => n.Class.ToUpperInvariant() is "MEDIA" or "CAMERA") };

            bool controller = node.Kind == UsbNodeKind.Controller;
            // A controller's ports are on its root hubs. Old Windows versions make one for USB 2 and one for USB 3.
            var hubs = controller ? node.Children.Where(n => n.Kind == UsbNodeKind.RootHub).ToList() : [node];
            var free = hubs.Select(h => freePorts(h.Id)).OfType<int>().ToList();
            var result = new UsbChainNode
            {
                Source = node,
                Attach = controller ? attach(node.Id) : UsbAttach.Unknown,
                FreePorts = free.Count == 0 || controller && WiredForUsb3Only(node.Id) ? null : free.Sum(),
            };
            result.Children.AddRange(hubs.SelectMany(h => h.Children).Select(Convert)
                // A USB 3 hub is two hubs to Windows. Its empty USB 3 half has nothing to show.
                .Where(n => n.Kind != UsbNodeKind.Hub || n.Children.Count > 0 || n.FreePorts != 0)
                .OrderBy(n => n.Kind == UsbNodeKind.Hub));
            return result;
        }

        return [.. roots.Where(r => r.Kind == UsbNodeKind.Controller).Select(Convert)
            .OrderBy(c => c.Attach switch { UsbAttach.Cpu => 0, UsbAttach.Chipset => 1, _ => 2 })
            .ThenByDescending(c => c.Children.Count)];
    }

    /// <summary>
    /// Intel puts a Type-C controller into the CPU, but only its USB 3 lanes. The USB 2 pair of the same
    /// socket, which every mouse uses, goes to the chipset. So it never has a port for a mouse.
    /// </summary>
    private static bool WiredForUsb3Only(string controllerId) =>
        UsbMapProbe.PciPath(controllerId) is [{ Vendor: 0x8086, Bus: 0, Device: 0x0d }, ..];

    /// <summary>Decides from PCI ids and positions alone. The first step is the controller, then each bridge above it.</summary>
    internal static UsbAttach AttachOf(IReadOnlyList<PciStep> path)
    {
        if (path.Count == 0) return UsbAttach.Unknown;
        var controller = path[0];

        // AMD chipsets: 43xx (300 to 800 series), and the switch in front of the X570 and TRX40, whose
        // USB controller has the same id as the one in the CPU.
        if (path.Any(p => p.Vendor == 0x1022 && (p.Product >> 8 == 0x43 || p.Product is 0x57a3 or 0x57a4 or 0x57ad))) return UsbAttach.Chipset;
        if (path.Any(p => p.Vendor == 0x1022))
            // 78xx and 79xx are from before Ryzen, on the board or in the CPU.
            return controller.Vendor == 0x1022 && controller.Product >> 8 is 0x78 or 0x79 ? UsbAttach.Unknown : UsbAttach.Cpu;

        // Intel: the last step is on the CPU's own bus, or on 80h with the 800-series chipset.
        var root = path[^1];
        if (root.Vendor != 0x8086 || root.Bus is not (0 or 0x80)) return UsbAttach.Unknown;
        if (path.Count == 1)
            return root.Device switch
            {
                0x0d => UsbAttach.Cpu,
                0x14 => IntelWithoutChipset.Contains(root.Product) ? UsbAttach.Cpu : UsbAttach.Chipset,
                0x1a or 0x1d => UsbAttach.Chipset, // USB 2 controllers of older chipsets
                _ => UsbAttach.Unknown,
            };
        return root.Device switch
        {
            1 or 6 when root.Bus == 0 => UsbAttach.Cpu, // graphics and SSD lanes
            0x1b or 0x1c or 0x1d => UsbAttach.Chipset,
            _ => UsbAttach.Unknown,
        };
    }

    /// <summary>From USB class codes, which are the same in every Windows language. Names are not used.</summary>
    internal static UsbLook LookOf(UsbNode device)
    {
        var parts = UsbChainNode.Self(device).OrderBy(n => n.Id.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? n.Id[at..] : "", StringComparer.OrdinalIgnoreCase).ToList();
        bool Is(string code) => parts.Any(n => n.CompatibleIds.Contains(@"USB\" + code, StringComparison.OrdinalIgnoreCase));
        bool Driver(string name) => parts.Any(n => n.Class.Equals(name, StringComparison.OrdinalIgnoreCase));

        // A webcam also has a microphone and a security key also types, so these come first.
        if (Is("Class_0e") || Driver("Camera") || Driver("Image")) return UsbLook.Camera;
        if (Is("Class_0b")) return UsbLook.Key;
        // Most gaming mice and keyboards have an interface of the other kind too. The first one is the main one.
        foreach (var part in parts)
        {
            if (part.CompatibleIds.Contains(@"USB\Class_03&SubClass_01&Prot_02", StringComparison.OrdinalIgnoreCase)) return UsbLook.Mouse;
            if (part.CompatibleIds.Contains(@"USB\Class_03&SubClass_01&Prot_01", StringComparison.OrdinalIgnoreCase)) return UsbLook.Keyboard;
        }

        if (Is("Class_01") || Driver("MEDIA")) return UsbLook.Audio;
        if (Is("Class_08")) return UsbLook.Storage;
        if (Is("Class_e0") || Driver("Bluetooth")) return UsbLook.Radio;
        if (Is("MS_COMP_XUSB") || Is("Class_ff&SubClass_5d")) return UsbLook.Gamepad;
        return Is("Class_07") ? UsbLook.Printer : UsbLook.Other;
    }

    /// <summary>From the controller to the device, or empty when the device is not in the tree.</summary>
    public static IReadOnlyList<UsbChainNode> PathTo(IEnumerable<UsbChainNode> roots, string? deviceId)
    {
        if (deviceId == null) return [];
        foreach (var node in roots)
        {
            if (node.Owns(deviceId)) return [node];
            if (PathTo(node.Children, deviceId) is { Count: > 0 } rest) return [node, .. rest];
        }

        return [];
    }

    /// <summary>What could be tried for this mouse. It names things to test and promises nothing.</summary>
    public static IReadOnlyList<UsbAdvice> Advise(IReadOnlyList<UsbChainNode> roots, string? mouseId)
    {
        var path = PathTo(roots, mouseId);
        if (path.Count == 0) return [];
        var (controller, mouse) = (path[0], path[^1]);
        var advice = new List<UsbAdvice>();
        if (path.FirstOrDefault(n => n.Kind == UsbNodeKind.Hub) is { } hub) advice.Add(new(UsbAdviceKind.Hub, hub));

        if (controller.Attach == UsbAttach.Chipset)
        {
            var direct = roots.Where(r => r is { Attach: UsbAttach.Cpu, FreePorts: not null }).ToList();
            if (direct.Any(r => r.FreePorts > 0)) advice.Add(new(UsbAdviceKind.CpuPort));
            else if (direct.SelectMany(r => r.Children).FirstOrDefault(n => n.Source.PortType == "external port") is { } other)
                advice.Add(new(UsbAdviceKind.CpuPortBusy, other));
        }

        // Sound on the mainboard is not something anyone can move.
        var streams = Devices(controller).Where(d => d.Streams && d != mouse && d.Source.PortType != "internal port").ToArray();
        if (streams.Length > 0 && roots.Any(r => r != controller && r.FreePorts > 0)) advice.Add(new(UsbAdviceKind.Shared, streams));
        return advice.Count > 0 ? advice : [new(UsbAdviceKind.Good)];
    }

    public static IEnumerable<UsbChainNode> Devices(UsbChainNode node) =>
        node.Kind == UsbNodeKind.Device ? [node] : node.Children.SelectMany(Devices);
}
