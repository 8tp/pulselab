#if WINDOWS
using PulseLab.Core;
using PulseLab.Windows.System;

namespace PulseLab.Tests;

public class UsbChainTests
{
    private static PciStep Pci(ushort vendor, ushort product, uint device = 0, uint bus = 0) => new(vendor, product, bus, device);

    [Fact]
    public void AttachFollowsThePciTree()
    {
        // Intel: the chipset controller and an extra chip behind a chipset port, as on a Z790 board.
        Assert.Equal(UsbAttach.Chipset, UsbChain.AttachOf([Pci(0x8086, 0x7a60, 0x14)]));
        Assert.Equal(UsbAttach.Chipset, UsbChain.AttachOf([Pci(0x1b21, 0x2142, bus: 5), Pci(0x8086, 0x7a39, 0x1c)]));
        Assert.Equal(UsbAttach.Cpu, UsbChain.AttachOf([Pci(0x8086, 0xa71e, 0x0d)]));
        Assert.Equal(UsbAttach.Cpu, UsbChain.AttachOf([Pci(0x1912, 0x0014, bus: 2), Pci(0x8086, 0xa70d, 1)]));
        // The 800-series chipset has its own bus. Core Ultra laptops have no separate chipset.
        Assert.Equal(UsbAttach.Chipset, UsbChain.AttachOf([Pci(0x8086, 0x7f6e, 0x14, 0x80)]));
        Assert.Equal(UsbAttach.Cpu, UsbChain.AttachOf([Pci(0x8086, 0x7e7d, 0x14)]));

        // AMD: the same controller id is in the CPU and in the X570 chipset. The switch above it tells them apart.
        Assert.Equal(UsbAttach.Cpu, UsbChain.AttachOf([Pci(0x1022, 0x149c, 0, 0x0e), Pci(0x1022, 0x1484, 7)]));
        Assert.Equal(UsbAttach.Chipset, UsbChain.AttachOf([Pci(0x1022, 0x149c, 0, 9), Pci(0x1022, 0x57a4, 8, 3), Pci(0x1022, 0x57ad, 0, 2), Pci(0x1022, 0x1483, 1)]));
        Assert.Equal(UsbAttach.Chipset, UsbChain.AttachOf([Pci(0x1022, 0x43f7, 0, 0x0d), Pci(0x1022, 0x43f5, 12, 3), Pci(0x1022, 0x43f4, 0, 2), Pci(0x1022, 0x14db, 2)]));
        Assert.Equal(UsbAttach.Cpu, UsbChain.AttachOf([Pci(0x1b21, 0x2426, bus: 3), Pci(0x1022, 0x14db, 2)]));

        // No claim where the tree does not say.
        Assert.Equal(UsbAttach.Unknown, UsbChain.AttachOf([]));
        Assert.Equal(UsbAttach.Unknown, UsbChain.AttachOf([Pci(0x1022, 0x7814, 0x10)]));
        Assert.Equal(UsbAttach.Unknown, UsbChain.AttachOf([Pci(0x8086, 0x1138, bus: 0x3a), Pci(0x8086, 0x1234, 7)]));
        Assert.Equal(UsbAttach.Unknown, UsbChain.AttachOf([Pci(0x15ad, 0x0779, bus: 2)]));
    }

    [Fact]
    public void HubsAreFoundByClassNotByName()
    {
        Assert.Equal(UsbNodeKind.Hub, UsbMapProbe.Classify(@"USB\VID_05E3&PID_0610\1", @"USB\USB20_HUB"));
        Assert.Equal(UsbNodeKind.Hub, UsbMapProbe.Classify(@"USB\VID_05E3&PID_0610\1", "USB\\Class_09&SubClass_00\0USB\\Class_09"));
        Assert.Equal(UsbNodeKind.RootHub, UsbMapProbe.Classify(@"USB\ROOT_HUB30\1", ""));
        Assert.Equal(UsbNodeKind.Interface, UsbMapProbe.Classify(@"USB\VID_1234&PID_0001&MI_01\1", "USB\\Class_03"));
        Assert.Equal(UsbNodeKind.Device, UsbMapProbe.Classify(@"USB\VID_1234&PID_0001\1", "USB\\COMPOSITE"));
        Assert.Equal(@"USB\VID_05E3&PID_0608\5&cc3f949&0&13", UsbPortProbe.InstanceId(@"\\?\USB#VID_05E3&PID_0608#5&cc3f949&0&13#{f18a0e88-c30c-11d0-8815-00a0c906bed8}"));
        Assert.Equal("", UsbPortProbe.InstanceId(""));
    }

    private static UsbNode Node(string id, UsbNodeKind kind, params UsbNode[] children) => Node(id, kind, "", children);

    private static UsbNode Node(string id, UsbNodeKind kind, string type, params UsbNode[] children)
    {
        var node = new UsbNode { Id = id, Name = id, Kind = kind, Class = type, PortType = "external port" };
        node.Children.AddRange(children);
        return node;
    }

    private static IReadOnlyList<UsbChainNode> Build(int chipsetFree, int cpuFree, params UsbNode[] onChipset) => UsbChain.Build(
    [
        Node("chipset", UsbNodeKind.Controller, Node("rootA", UsbNodeKind.RootHub, onChipset)),
        Node("cpu", UsbNodeKind.Controller, Node("rootB", UsbNodeKind.RootHub, Node("printer", UsbNodeKind.Device))),
    ], id => id == "cpu" ? UsbAttach.Cpu : UsbAttach.Chipset, id => id switch { "rootA" => chipsetFree, "rootB" => cpuFree, "empty" => 0, _ => null });

    private static readonly UsbNode Mouse = Node("mouse", UsbNodeKind.Device, Node("mouse-if1", UsbNodeKind.Interface, "HIDClass"));
    private static readonly UsbNode Headset = Node("headset", UsbNodeKind.Device, Node("headset-if0", UsbNodeKind.Interface, "MEDIA"));

    private static IEnumerable<(UsbAdviceKind, string)> Advise(IReadOnlyList<UsbChainNode> chain, string mouse) =>
        UsbChain.Advise(chain, mouse).Select(a => (a.Kind, a.About));

    [Fact]
    public void PicturesFollowTheUsbClass()
    {
        static UsbLook Look(string own, params string[] interfaces)
        {
            static UsbNode Part(string id, string codes) => new() { Id = id, Name = "", Kind = UsbNodeKind.Interface, CompatibleIds = string.Join('\0', codes.Split(' ').Select(c => @"USB\" + c)) };
            var device = Part(@"USB\VID_1&PID_1\1", own);
            // Windows lists interfaces by name, not by number.
            device.Children.AddRange(interfaces.Select((codes, i) => Part($@"USB\VID_1&PID_1&MI_{i:00}\1", codes)).Reverse());
            return UsbChain.LookOf(device);
        }

        const string Mouse = "Class_03&SubClass_01&Prot_02", Keys = "Class_03&SubClass_01&Prot_01", Hid = "Class_03&SubClass_00&Prot_00", Vendor = "Class_ff&SubClass_ff&Prot_ff";
        Assert.Equal(UsbLook.Mouse, Look(Mouse));
        Assert.Equal(UsbLook.Mouse, Look("COMPOSITE", Mouse, Keys));
        Assert.Equal(UsbLook.Keyboard, Look("COMPOSITE", Keys, Mouse, Hid));
        Assert.Equal(UsbLook.Key, Look("COMPOSITE", Keys, Hid, "Class_0b&SubClass_00&Prot_00"));
        Assert.Equal(UsbLook.Camera, Look("COMPOSITE", "Class_0e&SubClass_03&Prot_00", "Class_01&SubClass_02&Prot_00"));
        Assert.Equal(UsbLook.Audio, Look("COMPOSITE", "Class_01&SubClass_00&Prot_20", Hid));
        Assert.Equal(UsbLook.Storage, Look("Class_08&SubClass_06&Prot_50"));
        Assert.Equal(UsbLook.Gamepad, Look("MS_COMP_XUSB10 Class_ff&SubClass_5d&Prot_01"));
        Assert.Equal(UsbLook.Other, Look("DevClass_00&SubClass_00&Prot_00 COMPOSITE", Vendor, Hid));
    }

    [Fact]
    public void AdviceNamesWhatCanBeTried()
    {
        var chain = Build(2, 1, Node("hub", UsbNodeKind.Hub, Mouse, Headset), Node("empty", UsbNodeKind.Hub));
        Assert.Equal(["cpu", "chipset"], chain.Select(c => c.Id));
        Assert.Equal(["hub"], chain[1].Children.Select(c => c.Id)); // the empty USB 3 half is left out
        Assert.Equal(["chipset", "hub", "mouse"], UsbChain.PathTo(chain, "mouse-if1").Select(n => n.Id));
        Assert.Equal([(UsbAdviceKind.Hub, "hub"), (UsbAdviceKind.CpuPort, ""), (UsbAdviceKind.Shared, "headset")], Advise(chain, "mouse-if1"));

        Assert.Equal([(UsbAdviceKind.CpuPortBusy, "printer")], Advise(Build(0, 0, Mouse, Headset), "mouse"));
    }

    [Fact]
    public void ARunKeepsTheWayInWords()
    {
        var chain = Build(2, 1, Node("hub", UsbNodeKind.Hub, Mouse));
        Assert.Equal(["CPU", ResultText.Chipset, "chipset", "hub"], UsbChain.Route(UsbChain.PathTo(chain, "mouse"))!);
        Assert.Equal(["CPU", "cpu"], UsbChain.Route(UsbChain.PathTo(chain, "printer"))!);
        Assert.Null(UsbChain.Route([]));
        Assert.Equal("Intel USB 3.20", UsbChain.ShortName("Intel(R) USB 3.20 eXtensible Host Controller - 1.20 (Microsoft)"));
    }

    [Fact]
    public void NothingIsSuggestedWithoutABetterPort()
    {
        // A PC whose ports all go through the chipset, like most Intel desktops.
        var only = Build(3, 0, Mouse, Headset).Where(c => c.Attach == UsbAttach.Chipset).ToList();
        Assert.Equal([(UsbAdviceKind.Good, "")], Advise(only, "mouse"));
        Assert.Empty(UsbChain.Advise(only, "bluetooth mouse"));
        Assert.Empty(UsbChain.Advise(only, null));
    }
}
#endif
