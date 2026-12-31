#if WINDOWS
using System.Text.Json;
using PulseLab.Windows.Devices;
using PulseLab.Windows.System;

namespace PulseLab.Tests;

public class MouseInfoTests
{
    [Fact]
    public void OnlyFreshBoundedBridgeReadingsAreProjected()
    {
        var sample = """
            {"version":"1.0.5","activeGames":["private"],"batteries":[
                {"deviceName":"A","deviceId":"private","percent":0,"charging":true,"stale":false,"dpi":1600,"pollingRateHz":8000},
                {"deviceName":"B","percent":50,"charging":true,"stale":true},
                {"deviceName":"C","percent":255,"charging":false,"stale":false},
                {"deviceName":"D","percent":90,"charging":true},
                {"deviceName":"E","percent":"90","charging":false,"stale":false}
            ]}
            """u8.ToArray();
        var rows = OpenMouse.Parse(sample)!;
        Assert.Equal(new BridgeReading("A", 0, true, 1600, 8000), Assert.Single(rows));
        Assert.DoesNotContain("private", JsonSerializer.Serialize(rows));
        Assert.Null(OpenMouse.Parse("oops"u8.ToArray()));
        Assert.Null(OpenMouse.Parse("{}"u8.ToArray()));
    }

    [Fact]
    public void SettingsWithoutBatteryUseRecentlySeenConnectedRowsOnly()
    {
        var sample = """
            {"version":"1.0.5","foregroundApplication":{"name":"private"},"batteries":[],"knownDevices":[
                {"id":"private","name":"OP1","connected":true,"state":"connected","lastSeenSecondsAgo":127,"dpi":3200,"pollingRateHz":8000},
                {"name":"Other","connected":true,"state":"connected","lastSeenSecondsAgo":719,"dpi":0,"pollingRateHz":500},
                {"name":"Old","connected":true,"state":"connected","lastSeenSecondsAgo":720,"dpi":1600},
                {"name":"Missing","connected":true,"state":"connected","dpi":800},
                {"name":"Gone","connected":false,"state":"connected","lastSeenSecondsAgo":1,"dpi":800},
                {"name":"Sleep","connected":true,"state":"asleep","lastSeenSecondsAgo":1,"dpi":800},
                {"name":"Battery","connected":true,"state":"connected","lastSeenSecondsAgo":1,"percent":77,"charging":true,"dpi":800},
                {"name":"Bad","connected":true,"state":"connected","lastSeenSecondsAgo":1,"dpi":"800","pollingRateHz":-1},
                {"name":"Bare","connected":true,"state":"connected","lastSeenSecondsAgo":1},
                {"name":"Bad\nName","connected":true,"state":"connected","lastSeenSecondsAgo":1,"dpi":800},
                1, null
            ]}
            """u8.ToArray();
        var rows = OpenMouse.Parse(sample)!;
        Assert.Collection(rows,
            row => Assert.Equal(new BridgeReading("OP1", null, false, 3200, 8000, 127), row),
            row => Assert.Equal(new BridgeReading("Other", null, false, null, 500, 719), row));
        Assert.DoesNotContain("private", JsonSerializer.Serialize(rows));
    }

    [Fact]
    public void BridgeRowLimitIsSharedAndPrefersBatteryReadings()
    {
        var sample = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = "1.0.5",
            batteries = new[] { new { deviceName = "Wireless", percent = 42, charging = false, stale = false } },
            knownDevices = Enumerable.Range(0, 20).Select(i => new
            {
                name = $"Wired {i}", connected = true, state = "connected", lastSeenSecondsAgo = 0, dpi = 800,
            }),
        });
        var rows = OpenMouse.Parse(sample)!;
        Assert.Equal(16, rows.Count);
        Assert.Equal(42, rows[0].Percent);
        Assert.Equal("Wired 14", rows[^1].DeviceName);
    }

    [Fact]
    public void OnlyKnownParentsAndBatteryRange()
    {
        Assert.Equal("USB", UsbMapProbe.Transport(@"USB\VID_1234"));
        Assert.Equal("Bluetooth LE", UsbMapProbe.Transport(@"bthledevice\data"));
        Assert.Equal("Bluetooth", UsbMapProbe.Transport(@"BTHENUM\data"));
        Assert.Null(UsbMapProbe.Transport(@"HID\VID_1234"));
        Assert.Equal(0, BluetoothBattery.Percent(0));
        Assert.Equal(100, BluetoothBattery.Percent(100));
        Assert.Null(BluetoothBattery.Percent(101));
    }
}
#endif
