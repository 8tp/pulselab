using System.Runtime.InteropServices;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PulseLab.Windows.System;

public sealed record AllocatedIrq(uint Number, ushort Group, string Mask);
public sealed record AffinityCheck(string InstanceId, string Name, uint? Policy, string? ConfiguredMask,
    IReadOnlyList<AllocatedIrq> Allocated, string Status, uint? ConfigManagerError);

/// <summary>Read-only snapshot of requested policy vs allocated IRQ resources. No inference from driver names.</summary>
public static class AffinityVerification
{
    public static AffinityCheck[] Read() => AffinityService.ListDevices()
        .Where(d => d.Kind == UsbNodeKind.Controller || d.Policy == AffinityService.PolicyTargetSpecific)
        .Select(d =>
        {
            var resources = new List<AllocatedIrq>();
            uint error = ReadResources(d.InstanceId, resources);
            return new AffinityCheck(d.InstanceId, d.Name, d.Policy, d.Mask?.ToString("X16"), resources,
                Compare(d.Policy, d.Mask, resources, error), error == 0 ? null : error);
        }).ToArray();

    internal static string Compare(uint? policy, ulong? mask, IReadOnlyList<AllocatedIrq> resources, uint error)
    {
        if (policy != AffinityService.PolicyTargetSpecific || mask is null or 0) return "NoExplicitTarget";
        if (error != 0 || resources.Count == 0 || resources.Any(r => r.Group != 0 || r.Mask == "0000000000000000"))
            return "Unknown";
        return resources.All(r => r.Mask == mask.Value.ToString("X16")) ? "ExactAllocation" : "DifferentAllocation";
    }

    // ALLOC_LOG_CONF yields resource lists (count zero), not ranges of possible values.
    internal static AllocatedIrq? Parse(ReadOnlySpan<byte> descriptor)
    {
        if (descriptor.Length < 24 || ReadUInt32LittleEndian(descriptor) != 0) return null;
        return new(ReadUInt32LittleEndian(descriptor[12..]), ReadUInt16LittleEndian(descriptor[10..]),
            ReadUInt64LittleEndian(descriptor[16..]).ToString("X16"));
    }

    private static uint ReadResources(string instanceId, List<AllocatedIrq> results)
    {
        const uint allocated = 2, irq = 4, end = 15, invalidData = 0x1f;
        uint rc = CM_Locate_DevNodeW(out uint node, instanceId, 0);
        if (rc != 0) return rc;
        rc = CM_Get_First_Log_Conf(out nint config, node, allocated);
        if (rc != 0) return rc;
        nint current = 0;
        try
        {
            while (true)
            {
                rc = CM_Get_Next_Res_Des(out nint next, current == 0 ? config : current, irq, 0, 0);
                if (rc == end) return 0;
                if (rc != 0) return rc;
                if (current != 0) CM_Free_Res_Des_Handle(current);
                current = next;
                rc = CM_Get_Res_Des_Data_Size(out uint size, current, 0);
                if (rc != 0) return rc;
                if (size is < 24 or > 65536 || !Environment.Is64BitProcess) return invalidData;
                byte[] data = new byte[size];
                rc = CM_Get_Res_Des_Data(current, data, size, 0);
                if (rc != 0) return rc;
                if (Parse(data) is not { } resource) return invalidData;
                results.Add(resource);
            }
        }
        finally
        {
            if (current != 0) CM_Free_Res_Des_Handle(current);
            CM_Free_Log_Conf_Handle(config);
        }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_First_Log_Conf(out nint config, uint node, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Next_Res_Des(out nint next, nint previous, uint type, nint outputType, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Res_Des_Data_Size(out uint size, nint handle, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Res_Des_Data(nint handle, [Out] byte[] data, uint size, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Free_Res_Des_Handle(nint handle);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Free_Log_Conf_Handle(nint handle);
}
