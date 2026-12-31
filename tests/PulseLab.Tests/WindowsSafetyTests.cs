#if WINDOWS
using Microsoft.Win32;
using PulseLab.Windows.System;

namespace PulseLab.Tests;

public class WindowsSafetyTests : IDisposable
{
    private const string Id = @"PCI\VEN_8086&DEV_7A60\3&11583659&0&A0";
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void BiosInfoReadsDatesAndSkipsTemplates()
    {
        BiosInfo Of(string? board, string? version, string? date) => BiosInfo.From(name => name switch { "BaseBoardProduct" => board, "BIOSVersion" => version, _ => date });
        Assert.Equal("Board X, 1.20, 2024-05-14", Of(" Board X ", "1.20", "05/14/2024").ToString());
        Assert.Equal("F4", Of("To Be Filled By O.E.M.", "F4", "14.05.2024").ToString());
        Assert.Equal("", Of("Default string", null, null).ToString());
        Assert.NotNull(BiosInfo.Read());
    }

    /// <summary>The time that PulseLab used itself comes from CPU cycles, which are turned into milliseconds.</summary>
    [Fact]
    public void ActivityCountsTheTimeThatTheProgramWorked()
    {
        var sampler = PcActivitySampler.Start()!;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 300) { }
        var activity = sampler.Stop()!;
        // Other tests run at the same time and add to it. On a busy PC this one can lose some of its time.
        Assert.InRange(activity.ProcessCpuMs, 100, Environment.ProcessorCount * activity.DurationSeconds * 1100);
    }

    [Fact]
    public void OnlySpecificPolicyCanCarryActiveMasks()
    {
        Assert.Null(AffinityService.ParseRequest(@"..\request.json"));
        Assert.Null(AffinityService.ParseRequest(Convert.ToBase64String("{}"u8.ToArray())));
        Assert.Throws<ArgumentOutOfRangeException>(() => AffinityService.MaskFromCpus([64]));
        Assert.True(AffinityService.ValidRequest(new(Id, 4, 1UL << 63), 64));
        Assert.False(AffinityService.ValidRequest(new(Id, 4, 1UL << 63), 63));
        Assert.False(AffinityService.ValidRequest(new(Id, 1, 1), 64));
        Assert.False(AffinityService.ValidRequest(new(Id, 4, 0), 64));
        Assert.False(AffinityService.ValidRequest(new(Id, 0, 1), 64));
        Assert.True(AffinityService.ValidRequest(new(Id, 0, null), 32));
        Assert.False(AffinityService.ValidRequest(new(Id + "\n", 4, 1), 64));
        Assert.False(AffinityService.ValidRequest(new(Id + @"\extra", 4, 1), 64));
        Assert.Equal("Targets CPUs 0, 63", AffinityService.DescribePolicy(4, (1UL << 63) + 1));
        Assert.Contains("inactive", AffinityService.DescribePolicy(1, 1));
        Assert.Equal(new byte[] { 3, 1, 0, 0, 0, 0, 0, 128 }, AffinityService.MaskBytes((1UL << 63) + 259));
        Assert.Equal(259ul, AffinityService.DecodeMask([3, 1]));
    }

    [Fact]
    public void RestorePreservesMaskTypesLengthsAndSignBits()
    {
        Assert.Equal(-1, Assert.IsType<int>(AffinityService.RegistryMask([255, 255, 255, 255], RegistryValueKind.DWord)));
        Assert.Equal(long.MinValue, Assert.IsType<long>(AffinityService.RegistryMask(
            AffinityService.MaskBytes(1UL << 63), RegistryValueKind.QWord)));
        Assert.Equal(new byte[] { 9, 0 }, Assert.IsType<byte[]>(AffinityService.RegistryMask([9, 0], RegistryValueKind.Binary)));
        Assert.Throws<InvalidDataException>(() => AffinityService.RegistryMask([1], RegistryValueKind.DWord));
        Assert.Throws<InvalidDataException>(() => AffinityService.RegistryMask([1], RegistryValueKind.String));
    }

    [Fact]
    public void SavedValuesRejectOverwriteSurvivesPartialRecoveryAndRetries()
    {
        var entries = new List<AffinityBackup>
        {
            new() { InstanceId = Id, HadMask = true, MaskBase64 = "/////w==", MaskKind = RegistryValueKind.DWord, HadPolicy = true, Policy = 1 },
            new() { InstanceId = Id + "1", HadMask = false, HadPolicy = false },
            new() { InstanceId = Id + "2", HadMask = true, MaskBase64 = "AQAAAAAAAAA=", MaskKind = RegistryValueKind.QWord, HadPolicy = false },
        };
        AffinityService.Begin(_dir, entries);
        Assert.Throws<IOException>(() => AffinityService.Begin(_dir, entries));
        var log = new List<string>();
        int calls = 0;
        Assert.Equal(4, AffinityService.Recover(_dir, b => { calls++; if (b.InstanceId == Id) throw new IOException(); }, log.Add));
        Assert.Equal(3, calls);
        Assert.Contains("2/3", log.Last());
        var restored = new List<AffinityBackup>();
        Assert.Equal(0, AffinityService.Recover(_dir, restored.Add, log.Add));
        Assert.Equal(0, AffinityService.Recover(_dir, restored.Add, log.Add));
        Assert.Equal(3, restored.Count);
        Assert.Equal(1, restored[0].Policy);
        Assert.Equal(RegistryValueKind.DWord, restored[0].MaskKind);
        Assert.Equal(RegistryValueKind.QWord, restored[2].MaskKind);
        Assert.False(restored[1].HadMask);
    }

    [Fact]
    public void BackupValidatesAllRecordsBeforeAnyWrite()
    {
        string active = Path.Combine(_dir, "active.json");
        string file = Path.Combine(_dir, "20251201-123456.json");
        OriginalsFile.Save(active, new AssignmentRecord("../outside", DateTimeOffset.UtcNow.ToString("O")));
        var restored = new List<AffinityBackup>();
        int Run() => AffinityService.Recover(_dir, restored.Add, _ => { });
        Assert.Throws<InvalidDataException>(() => Run());
        OriginalsFile.Save(active, new AssignmentRecord("20251201-123456", DateTimeOffset.UtcNow.ToString("O")));
        Assert.Throws<FileNotFoundException>(() => Run());
        string good = """{"InstanceId":"USB\\VID_0123\\ABC","HadMask":true,"MaskBase64":"AQ==","HadPolicy":true,"Policy":1}""";
        File.WriteAllText(file, $"[{good},{good.Replace("ABC", "..")}]");
        Assert.Throws<InvalidDataException>(() => Run());
        Assert.Empty(restored);
        File.WriteAllText(file, $"[{good}]");
        Assert.Equal(0, Run());
        Assert.Equal(RegistryValueKind.Binary, Assert.Single(restored).MaskKind);
    }

    [Fact]
    public void DeviceChangeFailsClosedAndKeepsUnverifiedRestores()
    {
        const string instance = @"USB\VID_3367&PID_1978&MI_00\6&183d46f9&0&0000_0";
        Assert.Equal(instance[..^2], DevicePowerService.DeviceId(instance));
        Assert.False(DevicePowerService.IsValidInstance(instance + "'"));
        string path = Path.Combine(_dir, "power.json");
        int calls = 0;
        int Write() { calls++; Assert.Contains(instance, DevicePowerService.Saved(path)); return 0; }
        Assert.Equal(6, DevicePowerService.Change(path, instance, false, () => null, Write));
        Assert.Equal(0, DevicePowerService.Change(path, instance, false, () => true, Write));
        Assert.Equal(4, DevicePowerService.Change(path, instance, true, () => false, () => 4));
        Assert.Contains(instance, DevicePowerService.Saved(path));
        Assert.Equal(0, DevicePowerService.Change(path, instance, true, () => false, Write));
        Assert.Empty(DevicePowerService.Saved(path));
        using (File.OpenRead(path))
            Assert.Throws<UnauthorizedAccessException>(() => DevicePowerService.Change(path, instance, false, () => true, Write));
        File.WriteAllText(path, "{");
        Assert.Contains("power.json", Assert.Throws<InvalidDataException>(() => DevicePowerService.Change(path, instance, false, () => true, Write)).Message);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void PowerRestoreKeepsOnlyFailuresAndRefusesLostBackups()
    {
        string path = Path.Combine(_dir, "original.json");
        var service = new PowerService(path);
        PowerBackupEntry Entry() => new()
        {
            PlanGuid = Guid.NewGuid(), SubGroup = new("2a737441-1930-4402-8d77-b2bebba308a3"),
            Setting = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226"), AcValue = 1, DcValue = 0,
        };
        var failed = Entry();
        OriginalsFile.Save(path, new[] { failed, Entry() });
        Assert.Equal((1, 1), service.RestoreMatching(_ => true, e =>
            e.PlanGuid == failed.PlanGuid ? throw new UnauthorizedAccessException() : true));
        Assert.Equal((0, 1), service.RestoreMatching(_ => true, _ => false));
        Assert.Equal(failed.PlanGuid, Assert.Single(OriginalsFile.Read<List<PowerBackupEntry>>(path)).PlanGuid);
        using (File.OpenRead(path))
            Assert.Throws<UnauthorizedAccessException>(() => service.RestoreMatching(_ => true, _ => throw new Exception("Must not write")));
        Assert.Equal((1, 0), service.RestoreMatching(_ => true, _ => true));
        Assert.False(service.HasBackups);
    }

    [Fact]
    public void PowerBackupKeepsTheFirstValueOfEachSideOnly()
    {
        Guid plan = Guid.NewGuid(), sub = new("2a737441-1930-4402-8d77-b2bebba308a3"), setting = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
        var saved = new List<PowerBackupEntry>();
        PowerService.Remember(saved, plan, sub, setting, onAc: true, 1);
        PowerService.Remember(saved, plan, sub, setting, onAc: true, 0);
        var entry = Assert.Single(saved);
        Assert.Equal((1u, null), (entry.AcValue, entry.DcValue));
        PowerService.Remember(saved, plan, sub, setting, onAc: false, 2);
        Assert.Equal((1u, 2u), (Assert.Single(saved).AcValue, entry.DcValue));
    }

    [Fact]
    public async Task HelperAnswersThroughThePipe()
    {
        var report = PulseLab.Core.InterruptAnalysis.Build(
            [new(0, 50_000, PulseLab.Core.InterruptEventKind.Dpc, 0x1000, "ndis.sys")], 10_000_000, 10, 8, eventsLost: 2, buffersLost: 1);
        var reply = await HelperPipe.RunAsync<PulseLab.Core.InterruptReport>(TimeSpan.FromSeconds(20),
            id => HelperPipe.Answer(id, () => new HelperReply<PulseLab.Core.InterruptReport>(0, report, null)));
        Assert.True(reply.Success);
        Assert.Equal(global::System.Text.Json.JsonSerializer.Serialize(report), global::System.Text.Json.JsonSerializer.Serialize(reply.Value));

        var failed = await HelperPipe.RunAsync<string>(TimeSpan.FromSeconds(20),
            id => HelperPipe.Answer<string>(id, () => throw new IOException("No room.")));
        Assert.Equal((1, null, "No room."), (failed.Code, failed.Value, failed.Error));
    }

    [Fact]
    public async Task HelperThatNeverConnectsLeavesItsExitCode()
    {
        Assert.Equal(HelperReply<string>.Cancelled,
            (await HelperPipe.RunAsync<string>(TimeSpan.FromSeconds(20), _ => HelperReply<string>.Cancelled)).Code);
        Assert.False((await HelperPipe.RunAsync<string>(TimeSpan.FromSeconds(20), _ => 0)).Success);
    }

    [Fact]
    public async Task HelperThatEndsHalfwayLeavesNoRawError()
    {
        async Task<HelperReply<string>> Killed(string sent, int exit) => await HelperPipe.RunAsync<string>(TimeSpan.FromSeconds(20), id =>
        {
            using var pipe = new global::System.IO.Pipes.NamedPipeClientStream(".", "PulseLab.Helper." + id, global::System.IO.Pipes.PipeDirection.Out);
            pipe.Connect(5000);
            pipe.Write(global::System.Text.Encoding.UTF8.GetBytes(sent));
            return exit;
        });

        foreach (string sent in new[] { "", "{\"Value\":\"ab" })
        {
            var reply = await Killed(sent, 0);
            Assert.Equal((false, null, null), (reply.Success, reply.Value, reply.Error));
        }

        Assert.Equal(-1073741510, (await Killed("", -1073741510)).Code);
    }

    [Fact]
    public void ReplyIsTakenOffTheArguments()
    {
        string id = Guid.NewGuid().ToString("N");
        string[] args = ["--undo-assignment", "--reply", id];
        Assert.Equal(id, HelperPipe.TakeReply(ref args));
        Assert.Equal(["--undo-assignment"], args);
        args = ["--undo-assignment", "--reply", "../pipe"];
        Assert.Null(HelperPipe.TakeReply(ref args));
        Assert.Equal(3, args.Length);
    }

    [Fact]
    public void BackupFolderIgnoresWhatOthersPutThere()
    {
        string root = Path.Combine(_dir, "PulseLab", "interrupt-originals"), target = Directory.CreateDirectory(Path.Combine(_dir, "elsewhere")).FullName;
        AffinityService.SecureRoot(root);
        string mine = Path.Combine(root, "active.json"), planted = Path.Combine(root, "planted.json");
        File.WriteAllText(mine, "{}");
        File.WriteAllText(planted, "{}");
        Directory.CreateDirectory(Path.Combine(root, "folder"));
        using var identity = global::System.Security.Principal.WindowsIdentity.GetCurrent();
        // With administrator rights the group owns new files, so a file of the person alone is a stranger's.
        bool elevated = identity.Owner != identity.User;
        if (elevated)
        {
            var file = new FileInfo(planted);
            var acl = file.GetAccessControl();
            acl.SetOwner(identity.User!);
            file.SetAccessControl(acl);
        }

        AffinityService.SecureRoot(root);

        Assert.True(File.Exists(mine));
        Assert.Equal(!elevated, File.Exists(planted));
        Assert.False(Directory.Exists(Path.Combine(root, "folder")));
        var rules = new DirectoryInfo(root).GetAccessControl();
        Assert.True(rules.AreAccessRulesProtected);
        Assert.True(new FileInfo(mine).GetAccessControl().GetAccessRules(true, false, typeof(global::System.Security.Principal.SecurityIdentifier)).Count == 0);

        // A folder that points somewhere else is moved away, and what it points to stays as it is.
        Directory.Delete(root, true);
        var made = global::System.Diagnostics.Process.Start(new global::System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{root}\" \"{target}\"") { CreateNoWindow = true })!;
        made.WaitForExit();
        Assert.Equal(0, made.ExitCode);
        File.WriteAllText(Path.Combine(target, "active.json"), "planted");
        AffinityService.SecureRoot(root);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        Assert.Equal("planted", File.ReadAllText(Path.Combine(target, "active.json")));
        foreach (string link in Directory.EnumerateDirectories(Path.GetDirectoryName(root)!, "*.untrusted-*")) Directory.Delete(link);
    }

    /// <summary>The offsets in evntrace.h. Windows takes a wrong clock or flag without a word.</summary>
    [Fact]
    public void TraceHeaderMatchesWindows()
    {
        static int At(string field) => (int)global::System.Runtime.InteropServices.Marshal.OffsetOf<EtwNative.WNODE_HEADER>(field);
        Assert.Equal((0, 4, 8, 16, 24, 40, 44), (At("BufferSize"), At("ProviderId"), At("HistoricalContext"), At("TimeStamp"), At("Guid"), At("ClientContext"), At("Flags")));
        Assert.Equal(48, global::System.Runtime.InteropServices.Marshal.SizeOf<EtwNative.WNODE_HEADER>());
    }

    [Fact]
    public void NamesNeverContainPartsOfADevicePath()
    {
        static (string, string) Model(string path) => PulseLab.Windows.Devices.MouseDevices.Model(path);
        Assert.Equal(("046D", "C547"), Model(@"\\?\HID#VID_046D&PID_C547&MI_00#8&2c5b0d4d&0&0000#{378de44c-56ef-11d1-bc8c-00a0c91405dd}"));
        Assert.Equal(("046D", "B35B"), Model(@"\\?\HID#{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&02046d_PID&b35b_REV&0015_c0ffee123456&Col01#a&2c5b0d4d&0&0000#{378de44c}"));
        Assert.Equal(("046D", "B01A"), Model(@"\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0002046d_PID&b01a&Col01#8&1d2c3b4a&0&0000#{378de44c}"));
        Assert.Equal(("", ""), Model(@"\\?\Root#RDP_MOU#0000#{378de44c}"));
        Assert.Equal("Mouse #1  (unknown device)", PulseLab.Windows.Devices.MouseDevices.BuildDisplayName(1, "", "", ""));
        Assert.Equal("USB device 046D:C547", UsbMapProbe.Unnamed(@"USB\VID_046D&PID_C547\SERIAL123"));
        Assert.Equal("USB device", UsbMapProbe.Unnamed(@"USB\SOMETHING\SERIAL123"));
        Assert.Equal("USB controller", UsbMapProbe.Unnamed(Id));
    }

    /// <summary>These scripts run as administrator, so nothing in a folder or variable of the user may take part.</summary>
    [Fact]
    public void ScriptsTakeCommandsFromWindowsAlone()
    {
        string windows = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");
        Assert.Equal(windows, DevicePowerService.RunScript("$env:PSModulePath").Trim(), ignoreCase: true);
        Assert.Equal("CimCmdlets", DevicePowerService.RunScript("(Get-Command Get-CimInstance).ModuleName").Trim());
        Assert.StartsWith(windows, DevicePowerService.RunScript("(Get-Module CimCmdlets -ListAvailable).Path").Trim(), StringComparison.OrdinalIgnoreCase);
        Assert.All(["COR_PROFILER_PATH", "CORECLR_ENABLE_PROFILING", "COMPlus_Version", "DOTNET_STARTUP_HOOKS"], name => Assert.True(DevicePowerService.LoadsCode(name)));
        Assert.False(DevicePowerService.LoadsCode("SystemRoot"));
    }

    [Fact]
    public void RestoreWithoutAnOriginalChangesNothing()
    {
        const string id = @"USB\VID_1111&PID_2222\ABC_0";
        string root = Path.Combine(_dir, "PulseLab", "device-originals"), path = Path.Combine(_dir, "device.json");
        Assert.Equal(DevicePowerService.NoOriginal, DevicePowerService.WriteVerified(id, true, root));
        Assert.Empty(Directory.EnumerateFiles(root, "*.json"));

        Assert.Equal(4, DevicePowerService.Change(path, id, false, () => true, () => 4));
        Assert.Equal(DevicePowerService.NoOriginal, DevicePowerService.Change(path, id, true, () => false, () => DevicePowerService.NoOriginal));
        Assert.Empty(DevicePowerService.Saved(path));
    }

    [Fact]
    public void OnlyOneTraceRunsAtATime()
    {
        using (TraceTurn.Take())
        {
            Exception? second = null;
            var thread = new Thread(() => { try { TraceTurn.Take().Dispose(); } catch (Exception ex) { second = ex; } });
            thread.Start();
            thread.Join();
            Assert.IsType<InvalidOperationException>(second);
        }

        TraceTurn.Take().Dispose();
    }

    [Fact]
    public void DeviceRevisionAndIdentityAreIndependent()
    {
        var a = UsbMapProbe.IdentityFor(@"USB\VID_0001&PID_0002\SERIAL", "MI_00", "USB\\VID_0001&REV_021B\0X");
        var b = UsbMapProbe.IdentityFor(@"usb\vid_0001&pid_0002\serial", "mi_00", "USB\\VID_0001&REV_0220");
        Assert.Equal("021B", a.Revision);
        Assert.Equal("0220", b.Revision);
        Assert.Equal(a.Identity, b.Identity);
        Assert.DoesNotContain("SERIAL", a.Identity);
        if (Environment.GetEnvironmentVariable("PULSELAB_CHECK_HID") is string path)
            Assert.Equal(Environment.GetEnvironmentVariable("PULSELAB_CHECK_REV"),
                UsbMapProbe.Identify(new(0, 0, path, "3367", "1978", "Mouse")).Revision);
    }

    [Fact]
    public void SuspendRestorePreservesAbsentDwordAndRefusesUnexpectedTypes()
    {
        string path = @"Software\PulseLab-Test-" + Guid.NewGuid().ToString("N");
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(path);
            Assert.Null(DevicePowerService.ReadSuspend(key));
            key.SetValue("SelectiveSuspendOn", 1);
            DevicePowerService.RestoreSuspend(key, null);
            DevicePowerService.RestoreSuspend(key, null);
            Assert.Empty(key.GetValueNames());
            DevicePowerService.RestoreSuspend(key, 0);
            Assert.Equal(0, DevicePowerService.ReadSuspend(key));
            key.SetValue("SelectiveSuspendOn", "1");
            Assert.Throws<InvalidDataException>(() => DevicePowerService.RestoreSuspend(key, 1));
            Assert.Equal("1", key.GetValue("SelectiveSuspendOn"));
        }
        finally { Registry.CurrentUser.DeleteSubKey(path, false); }
    }

    [Fact]
    public void DeniedDeviceChangeLeavesNoPendingBackupButUncertainWriteKeepsIt()
    {
        const string id = @"USB\VID_1111&PID_2222\ABC_0";
        string path = Path.Combine(_dir, "device.json");
        Assert.Equal(5, DevicePowerService.Change(path, id, false, () => true, () => 5));
        Assert.Empty(DevicePowerService.Saved(path));
        Assert.Equal(4, DevicePowerService.Change(path, id, false, () => true, () => 4));
        Assert.Single(DevicePowerService.Saved(path));
        Assert.Equal(0, DevicePowerService.Change(path, id, true, () => true, () => 0));
        Assert.Equal(0, DevicePowerService.Change(path, id, true, () => true, () => throw new Exception()));
        Assert.Empty(DevicePowerService.Saved(path));
    }

    [Fact]
    public void SignalModeUsesFractionalRateAndLeavesUnknownRefreshBlank()
    {
        var mode = new DisplayPath("Monitor", "1", null, null, 2560, 1440, 479989, 1000);
        Assert.Equal(479.989, mode.Hertz);
        Assert.Equal(2.08338, mode.PeriodMs!.Value, 5);
        Assert.Null((mode with { RateDenominator = 0 }).PeriodMs);
        Assert.Null((mode with { RateNumerator = 0 }).Hertz);
    }

    [Fact]
    public void OptionalReadOnlyLiveDeviceLookup()
    {
        if (Environment.GetEnvironmentVariable("PULSELAB_CHECK_DEVICE") is not string id) return;
        string root = Path.Combine(_dir, "PulseLab", "interrupt-originals");
        AffinityService.SecureRoot(root);
        using (OriginalsFile.Lock(Path.Combine(root, "active.json"))) AffinityService.SecureRoot(root);
        var settings = new PowerService().ReadAll();
        Assert.Equal(5, settings.Count);
        Assert.Equal((0u, 1u), (settings[0].AcValue, settings[0].DcValue));
        Assert.Equal("Moderate", settings[1].CurrentText);
        Assert.Equal(0u, settings[2].AcValue);
        Assert.Equal(100u, settings[3].AcValue);
        Assert.Equal(100u, settings[4].AcValue);
        var device = Assert.Single(DevicePowerService.List(), d => d.InstanceName == id);
        Assert.NotEqual(DevicePowerService.DeviceId(id), device.Name);
        Assert.Equal(device.AllowPowerOff, DevicePowerService.ReadExact(id));
    }
}
#endif
