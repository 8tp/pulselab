#if WINDOWS
using PulseLab.Windows.System;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PulseLab.Tests;

public class DeviceEvidenceTests
{
    [Fact]
    public void AllocationRequiresEveryDescriptorAndAnExplicitGroupZeroTarget()
    {
        byte[] data = new byte[24];
        WriteUInt32LittleEndian(data.AsSpan(12), 43);
        WriteUInt64LittleEndian(data.AsSpan(16), 1ul << 63);
        var irq = AffinityVerification.Parse(data)!;
        Assert.Equal(new AllocatedIrq(43, 0, "8000000000000000"), irq);
        string Check(AllocatedIrq[] irqs, uint error = 0) => AffinityVerification.Compare(4, 1ul << 63, irqs, error);
        Assert.Equal("ExactAllocation", Check([irq, irq]));
        Assert.Equal("DifferentAllocation", Check([irq, irq with { Mask = "0000000000000001" }]));
        Assert.Equal("Unknown", Check([]));
        Assert.Equal("Unknown", Check([irq], 5));
        Assert.Equal("Unknown", Check([irq with { Group = 1 }]));
        Assert.Equal("NoExplicitTarget", AffinityVerification.Compare(0, 1, [irq], 0));
        Assert.Null(AffinityVerification.Parse(data[..23]));
        data[0] = 1;
        Assert.Null(AffinityVerification.Parse(data));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void UcxRequiresControllerPortChainDeviceAndInterruptInPipe(int w)
    {
        var matcher = new UsbRouteMatcher(new(3, 1, 0, 10, 11, [2, 4]));
        byte[] controller = new byte[w + 28], device = new byte[3 * w + 32], pipe = new byte[3 * w + 7], completion = new byte[5 * w];
        controller[0] = device[0] = completion[0] = 1;
        controller[w + 4] = 3;
        controller[w + 8] = 1;
        device[2 * w] = pipe[0] = completion[w] = 2;
        pipe[2 * w] = completion[2 * w] = 3;
        device[3 * w + 4] = 2;
        device[3 * w + 8] = 2;
        device[3 * w + 12] = 5;
        new byte[] { 7, 5, 0x81, 2 }.CopyTo(pipe, 3 * w);
        matcher.Observe(3, 0, 12, w, controller);
        matcher.Observe(5, 0, 12, w, device);
        matcher.Observe(6, 0, 12, w, pipe);
        Assert.False(matcher.Available);
        pipe[3 * w + 3] = 3;
        matcher.Observe(6, 0, 12, w, pipe);
        Assert.False(matcher.Matches(true, w, completion));
        device[3 * w + 12] = 4;
        matcher.Observe(5, 0, 12, w, device);
        Assert.True(matcher.Available);
        Assert.True(matcher.Matches(true, w, completion));
        Assert.False(matcher.Matches(true, w, completion[..^1]));
        completion[2 * w]++;
        Assert.False(matcher.Matches(true, w, completion));
        matcher.Observe(15, 0, 12, w, device);
        Assert.False(matcher.Available);
    }

    [Fact]
    public void LegacyUsbRequiresMatchingModelRouteAndInterruptIn()
    {
        var matcher = new UsbRouteMatcher(new(3, 1, 0, 10, 11, [2]));
        byte[] data = new byte[99];
        data[8] = 3;
        data[12] = 1;
        data[28] = 10;
        data[30] = 11;
        data[32] = 1;
        data[36] = 2;
        new byte[] { 7, 5, 1, 3 }.CopyTo(data, 92);
        Assert.False(matcher.Matches(false, 8, data));
        data[94] |= 0x80;
        Assert.True(matcher.Matches(false, 8, data));
        data[30]++;
        Assert.False(matcher.Matches(false, 8, data));
    }
}
#endif
