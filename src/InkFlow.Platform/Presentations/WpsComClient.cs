using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using InkFlow.Platform.Displays;
using static InkFlow.Platform.Presentations.WpsAutomation;

namespace InkFlow.Platform.Presentations;

/// <summary>STA-confined connection. Only attach to running shows, never launch or quit WPS.</summary>
internal sealed class WpsComClient : IWpsClient
{
    // Some WPS builds register the Office-compatible moniker instead of KWPP.
    private static readonly Guid[] ApplicationIds =
    [
        new("44720441-94BF-4940-926D-4F38FECF2A48"),
        new("91493441-5A91-11CF-8700-00AA0060263B")
    ];

    private static readonly HashSet<string> PresentationExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ppt", ".pptx", ".pptm", ".pps", ".ppsx", ".ppsm", ".dps", ".dpt"
    };

    private IApplication? _application;
    private WpsSlide? _last;
    private long _nextDocumentScan;
    private bool _missingWindowHandle;

    public WpsSlide? Read()
    {
        try
        {
            if (_application is not null)
            {
                var current = ReadShow(_application);
                if (current is not null)
                {
                    return _last = current;
                }

                Disconnect();
            }

            foreach (var id in ApplicationIds)
            {
                const int unavailable = unchecked((int)0x800401E3); // MK_E_UNAVAILABLE
                int hr = GetActiveObject(in id, 0, out var app);
                if (hr == unavailable) continue;
                Marshal.ThrowExceptionForHR(hr);
                if (TryAttach(app)) return _last;
            }

            // A second WPS instance can register its document but not the application.
            if (Environment.TickCount64 >= _nextDocumentScan)
            {
                _nextDocumentScan = Environment.TickCount64 + 3000;
                if (HasVisibleWpsWindow()) TryRunningDocuments();
            }

            return _last;
        }
        catch
        {
            Disconnect();
            throw;
        }
    }

    public bool Step(nint expectedWindow, bool forward) =>
        ControlShow(expectedWindow, forward ? static view => view.Next() : static view => view.Previous());

    public bool Exit(nint expectedWindow) =>
        ControlShow(expectedWindow, static view => view.Exit());

    private bool ControlShow(nint expectedWindow, Action<IShowView> command)
    {
        if (_application is null || _last is null || expectedWindow != _last.Window)
        {
            return false;
        }

        try
        {
            using var windows = Own(_application.SlideShowWindows);
            int count = windows.Value.Count;
            for (int i = 1; i <= count; i++)
            {
                using var window = Own(windows.Value.Item(i));
                using var presentation = Own(window.Value.Presentation);
                if (DocumentKey(presentation.Value) != _last.DocumentKey ||
                    !TryLocate(window.Value, presentation.Value, out var hwnd, out _) ||
                    hwnd != expectedWindow) continue;
                using var view = Own(window.Value.View);
                // Let WPS advance an animation or follow its own slide order.
                command(view.Value);
                return true;
            }

            return false;
        }
        catch
        {
            Disconnect();
            throw;
        }
    }

    private bool TryAttach(object? candidate)
    {
        if (candidate is null) return false;
        _missingWindowHandle = false;

        try
        {
            if (candidate is not IApplication app || ReadShow(app) is not { } current)
            {
                return false;
            }

            _application = app;
            _last = current;
            return true;
        }
        finally
        {
            if (_application is null) Marshal.ReleaseComObject(candidate);
        }
    }

    private WpsSlide? ReadShow(IApplication app)
    {
        // SlideShowWindows identifies the projected slide, unlike ActiveWindow
        // or the foreground window which may be the presenter console or InkFlow.
        using var windows = Own(app.SlideShowWindows);
        int count = windows.Value.Count;
        for (int i = 1; i <= count; i++)
        {
            using var window = Own(windows.Value.Item(i));
            using var presentation = Own(window.Value.Presentation);
            if (!TryLocate(window.Value, presentation.Value, out var hwnd, out var bounds)) continue;
            using var slides = Own(presentation.Value.Slides);
            using var view = Own(window.Value.View);
            using var slide = Own(view.Value.Slide);

            int page = slide.Value.SlideIndex;
            int total = slides.Value.Count;
            if (page < 1 || page > total) throw new COMException("WPS 正在切换幻灯片。");

            int id = slide.Value.SlideID;
            return new WpsSlide(hwnd, DocumentKey(presentation.Value), id > 0 ? id : -page, page, total, bounds);
        }

        return null;
    }

    private static string DocumentKey(IPresentation presentation)
    {
        string path = presentation.FullName;
        return string.IsNullOrWhiteSpace(path) ? presentation.Name : path;
    }

    private bool TryLocate(IShowWindow window, IPresentation presentation, out nint hwnd, out RectPx bounds)
    {
        hwnd = 0;
        bounds = default;
        if (window.IsFullScreen == 0) return false;
        if (!_missingWindowHandle)
        {
            try
            {
                hwnd = window.HWND;
            }
            catch (COMException ex) when (ex.HResult is unchecked((int)0x80020003) or unchecked((int)0x80004001))
            {
                // WPS 12.1 declares HWND in its type library but rejects the dispatch call.
                _missingWindowHandle = true;
            }

            if (hwnd != 0) return TryGetBounds(hwnd, out bounds);
        }

        // Never assume the foreground window is the projection. With presenter
        // view it is typically the console, or it may be InkFlow itself.
        var name = presentation.Name;
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (_last is { } cached && MatchesShow(cached.Window, name) && TryGetBounds(cached.Window, out bounds))
        {
            hwnd = cached.Window;
            return true;
        }

        nint match = 0;
        _ = EnumWindows((candidate, _) =>
        {
            if (!IsWindowVisible(candidate) || IsIconic(candidate) || !MatchesShow(candidate, name)
                || !IsWpsWindow(candidate)) return true;
            if (match != 0)
            {
                match = 0; // More than one plausible show. Do not guess.
                return false;
            }
            match = candidate;
            return true;
        }, 0);
        hwnd = match;
        return TryGetBounds(hwnd, out bounds);
    }

    private static bool MatchesShow(nint hwnd, string name)
    {
        var title = new StringBuilder(512);
        return GetWindowTextW(hwnd, title, title.Capacity) > 0 && IsProjectionTitle(title.ToString(), name);
    }

    internal static bool IsProjectionTitle(string title, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string caption = title.TrimEnd();
        string? suffix = new[] { $"[{name}]", $"【{name}】", " - " + name, " – " + name }
            .FirstOrDefault(text => caption.EndsWith(text, StringComparison.OrdinalIgnoreCase));
        if (suffix is null) return false;
        var prefix = caption[..^suffix.Length];
        return !prefix.Contains("Presenter", StringComparison.OrdinalIgnoreCase)
            && !prefix.Contains("演讲者") && !prefix.Contains("演示者")
            && (prefix.Contains("Slide Show", StringComparison.OrdinalIgnoreCase)
                || prefix.Contains("SlideShow", StringComparison.OrdinalIgnoreCase)
                || prefix.Contains("放映"));
    }

    private static bool TryGetBounds(nint hwnd, out RectPx bounds)
    {
        bounds = default;
        if (hwnd == 0 || !IsWindowVisible(hwnd) || IsIconic(hwnd) || !GetWindowRect(hwnd, out var rect)
            || rect.Right <= rect.Left || rect.Bottom <= rect.Top || !IsWpsWindow(hwnd))
        {
            return false;
        }

        bounds = new RectPx(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        return true;
    }

    // The same COM class can also point to Microsoft PowerPoint. Never steer it.
    private static bool IsWpsWindow(nint hwnd)
    {
        if (GetWindowThreadProcessId(hwnd, out uint pid) == 0) return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName.ToLowerInvariant() is "wps" or "wpp" or "wpsoffice";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Window closed or inaccessible.
            return false;
        }
    }

    private static bool HasVisibleWpsWindow()
    {
        bool found = false;
        _ = EnumWindows((hwnd, _) =>
        {
            found = IsWindowVisible(hwnd) && !IsIconic(hwnd) && IsWpsWindow(hwnd);
            return !found;
        }, 0);
        return found;
    }

    private void TryRunningDocuments()
    {
        GetRunningObjectTable(0, out var rot);
        using var table = Own(rot);
        rot.EnumRunning(out var enumerator);
        using var entries = Own(enumerator);
        CreateBindCtx(0, out var context);
        using var binding = Own(context);

        var item = new IMoniker[1];
        while (enumerator.Next(1, item, 0) == 0)
        {
            using var moniker = Own(item[0]);
            try
            {
                moniker.Value.GetDisplayName(context, null, out string name);
                if (!PresentationExtensions.Contains(Path.GetExtension(name))) continue;
                if (rot.GetObject(moniker.Value, out var obj) != 0 || obj is null) continue;

                using var document = Own(obj);
                if (obj is IPresentation presentation && TryAttach(presentation.Application)) return;
            }
            catch (COMException)
            {
                // A stale or unrelated moniker must not hide the next running document.
            }
        }
    }

    public void Dispose() => Disconnect();

    private void Disconnect()
    {
        _missingWindowHandle = false;
        _last = null;
        var app = _application;
        _application = null;
        if (app is not null)
        {
            // An instance found only via its document needs immediate rediscovery
            // after a transient failure, before the monitor ends the lesson.
            _nextDocumentScan = 0;
            Marshal.ReleaseComObject(app);
        }
    }

    // Every property returning a COM reference must be released on the same STA.
    private static ComLease<T> Own<T>(T value) where T : class =>
        new(value ?? throw new COMException("WPS 暂时无法读取放映信息。"));

    private readonly ref struct ComLease<T>(T value) where T : class
    {
        public T Value { get; } = value;
        public void Dispose() => Marshal.ReleaseComObject(Value);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        internal int Left, Top, Right, Bottom;
    }

    [DllImport("oleaut32.dll")]
    private static extern int GetActiveObject(in Guid clsid, nint reserved, [MarshalAs(UnmanagedType.IUnknown)] out object app);

    [DllImport("ole32.dll", PreserveSig = false)]
    private static extern void GetRunningObjectTable(int reserved, out IRunningObjectTable table);

    [DllImport("ole32.dll", PreserveSig = false)]
    private static extern void CreateBindCtx(int reserved, out IBindCtx context);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowTextW(nint hwnd, StringBuilder value, int length);

    private delegate bool EnumWindowCallback(nint hwnd, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowCallback callback, nint data);
}
