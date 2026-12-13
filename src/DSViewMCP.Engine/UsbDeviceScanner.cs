using System.Management;
using DSViewMCP.Contracts;

namespace DSViewMCP.Engine;

public static class UsbDeviceScanner
{
    // DreamSourceLab's USB vendor ID. All DSLogic/DSCope instruments use it.
    private const string DreamSourceVendorId = "VID_2A0E";

    public static UsbDeviceInfo[] Scan()
    {
        var result = new List<UsbDeviceInfo>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceID, Name, Caption, Manufacturer, Status, Description FROM Win32_PnPEntity");
            using var collection = searcher.Get();
            foreach (ManagementObject item in collection)
            {
                var id = item["DeviceID"] as string ?? "";
                if (!id.Contains(DreamSourceVendorId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var name = item["Name"] as string
                           ?? item["Caption"] as string
                           ?? item["Description"] as string
                           ?? "DreamSourceLab instrument";
                var manufacturer = item["Manufacturer"] as string;
                var status = item["Status"] as string ?? "Unknown";

                result.Add(new UsbDeviceInfo
                {
                    Name = name,
                    InstanceId = id,
                    Manufacturer = manufacturer,
                    Status = status,
                    IsDreamSourceLab = true,
                });
            }
        }
        catch
        {
            // WMI is optional; devices are also reported by DSView itself.
        }

        return [.. result];
    }

    public static string? DescribeModel(UsbDeviceInfo device)
    {
        var id = device.InstanceId.ToUpperInvariant();
        if (id.Contains("PID_0020"))
        {
            return "DSLogic Plus";
        }

        if (id.Contains("PID_0021"))
        {
            return "DSLogic U3Pro16";
        }

        if (id.Contains("PID_0022"))
        {
            return "DSLogic U3Pro32";
        }

        if (id.Contains("PID_0030") || id.Contains("PID_0031") || id.Contains("PID_0032"))
        {
            return "DSCope";
        }

        return device.Name;
    }
}
