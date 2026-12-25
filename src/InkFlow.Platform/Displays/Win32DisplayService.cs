using System.Runtime.InteropServices;

namespace InkFlow.Platform.Displays;

public sealed class Win32DisplayService : IDisplayService
{
    public const int WmDisplayChange = 0x007E;

    private const int MdtEffectiveDpi = 0;
    private const int LogPixelsX = 88;
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;
    private const uint MonitorInfoPrimary = 0x00000001;
    private const int CchDeviceName = 32;

    public event EventHandler? DisplaysChanged;

    public IReadOnlyList<DisplayInfo> GetDisplays()
    {
        var displays = new List<DisplayInfo>();

        MonitorEnumProc callback = (nint hMonitor, nint _, nint _, nint _) =>
        {
            var info = new MONITORINFOEXW
            {
                cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>(),
                szDevice = string.Empty
            };

            if (!GetMonitorInfoW(hMonitor, ref info))
            {
                return true;
            }

            string rawDevice = (info.szDevice ?? string.Empty).Trim();
            string id = string.IsNullOrWhiteSpace(rawDevice)
                ? $"DISPLAY-{displays.Count + 1}"
                : rawDevice;

            string friendlyName = ResolveFriendlyName(rawDevice, id);
            double scaleFactor = QueryMonitorScaleFactor(hMonitor);
            bool isPrimary = (info.dwFlags & MonitorInfoPrimary) != 0;

            var boundsPx = ToRectPx(info.rcMonitor);
            var workAreaPx = ToRectPx(info.rcWork);

            displays.Add(new DisplayInfo(
                Id: id,
                FriendlyName: friendlyName,
                BoundsPx: boundsPx,
                WorkAreaPx: workAreaPx,
                ScaleFactor: scaleFactor,
                IsPrimary: isPrimary));

            return true;
        };

        _ = EnumDisplayMonitors(nint.Zero, nint.Zero, callback, nint.Zero);
        GC.KeepAlive(callback);

        if (displays.Count == 0)
        {
            int width = GetSystemMetrics(SmCxScreen);
            int height = GetSystemMetrics(SmCyScreen);
            if (width <= 0)
            {
                width = 1920;
            }

            if (height <= 0)
            {
                height = 1080;
            }

            var bounds = new RectPx(0, 0, width, height);
            displays.Add(new DisplayInfo(
                Id: @"\\.\DISPLAY1",
                FriendlyName: "Primary Display",
                BoundsPx: bounds,
                WorkAreaPx: bounds,
                ScaleFactor: QuerySystemFallbackScaleFactor(),
                IsPrimary: true));
        }

        return displays;
    }

    public DisplayInfo GetPrimaryDisplay()
    {
        IReadOnlyList<DisplayInfo> displays = GetDisplays();
        for (int i = 0; i < displays.Count; i++)
        {
            if (displays[i].IsPrimary)
            {
                return displays[i];
            }
        }

        return displays[0];
    }

    public DisplayInfo? FindById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        IReadOnlyList<DisplayInfo> displays = GetDisplays();
        for (int i = 0; i < displays.Count; i++)
        {
            if (string.Equals(displays[i].Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return displays[i];
            }
        }

        return null;
    }

    public bool HandleWindowMessage(int msg)
    {
        if (msg != WmDisplayChange)
        {
            return false;
        }

        NotifyDisplaysChanged();
        return true;
    }

    public void NotifyDisplaysChanged()
    {
        DisplaysChanged?.Invoke(this, EventArgs.Empty);
    }

    private static RectPx ToRectPx(RECT rect)
        => new(
            rect.Left,
            rect.Top,
            Math.Max(0, rect.Right - rect.Left),
            Math.Max(0, rect.Bottom - rect.Top));

    private static string ResolveFriendlyName(string deviceName, string fallbackId)
    {
        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            var monitorDevice = new DISPLAY_DEVICEW
            {
                cb = (uint)Marshal.SizeOf<DISPLAY_DEVICEW>(),
                DeviceName = string.Empty,
                DeviceString = string.Empty,
                DeviceID = string.Empty,
                DeviceKey = string.Empty
            };

            if (EnumDisplayDevicesW(deviceName, 0, ref monitorDevice, 0) &&
                !string.IsNullOrWhiteSpace(monitorDevice.DeviceString))
            {
                return monitorDevice.DeviceString.Trim();
            }
        }

        return fallbackId;
    }

    private static double QueryMonitorScaleFactor(nint hMonitor)
    {
        try
        {
            int hr = GetDpiForMonitor(hMonitor, MdtEffectiveDpi, out uint dpiX, out uint dpiY);
            if (hr == 0)
            {
                return DisplayCoordinateMath.ComputeScaleFactor(dpiX, dpiY);
            }
        }
        catch (DllNotFoundException)
        {
            // shcore.dll unavailable on older Windows builds; fall back to GDI system DPI.
        }
        catch (EntryPointNotFoundException)
        {
            // GetDpiForMonitor unavailable; fall back to GDI system DPI.
        }

        return QuerySystemFallbackScaleFactor();
    }

    private static double QuerySystemFallbackScaleFactor()
    {
        nint hdc = GetDC(nint.Zero);
        if (hdc != nint.Zero)
        {
            try
            {
                int systemDpi = GetDeviceCaps(hdc, LogPixelsX);
                if (systemDpi >= 24)
                {
                    return DisplayCoordinateMath.ComputeScaleFactor((uint)systemDpi, (uint)systemDpi);
                }
            }
            finally
            {
                _ = ReleaseDC(nint.Zero, hdc);
            }
        }

        return 1.0;
    }

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, nint lprcMonitor, nint dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchDeviceName)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICEW
    {
        public uint cb;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;

        public uint StateFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(
        nint hdc,
        nint lprcClip,
        MonitorEnumProc lpfnEnum,
        nint dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFOEXW lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevicesW(
        string? lpDevice,
        uint iDevNum,
        ref DISPLAY_DEVICEW lpDisplayDevice,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDc);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(
        nint hMonitor,
        int dpiType,
        out uint dpiX,
        out uint dpiY);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(nint hdc, int nIndex);
}
