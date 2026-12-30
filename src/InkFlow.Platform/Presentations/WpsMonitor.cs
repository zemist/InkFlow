using System.Diagnostics;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("InkFlow.Platform.Tests")]

namespace InkFlow.Platform.Presentations;

internal interface IWpsClient : IDisposable
{
    WpsSlide? Read();
    bool Step(nint expectedWindow, bool forward);
    bool Exit(nint expectedWindow);
}

// Exactly one STA owns all WPS calls, including discovery and cleanup. WPS can
// block on a modal dialog, so neither input nor shutdown waits for this thread.
public sealed class WpsMonitor : IDisposable
{
    private readonly record struct Request(nint Window, string Document, bool? Forward, long Created);
    private readonly Queue<Request> _requests = [];
    private readonly Func<IWpsClient> _createClient;
    private readonly Thread _thread;
    private volatile bool _stopped;

    public WpsMonitor() : this(() => new WpsComClient()) { }

    internal WpsMonitor(Func<IWpsClient> createClient)
    {
        _createClient = createClient;
        _thread = new Thread(Run) { IsBackground = true, Name = "InkFlow WPS" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    public event EventHandler<WpsSlide?>? Changed;
    public event EventHandler? CommandFailed;

    public void Start() => _thread.Start();
    public void Step(WpsSlide slide, bool forward) => Enqueue(slide, forward);
    public void Exit(WpsSlide slide) => Enqueue(slide, null);

    private void Enqueue(WpsSlide slide, bool? forward)
    {
        lock (_requests)
        {
            if (_stopped) return;
            if (forward is null) _requests.Clear();
            if (_requests.Count >= 6) return;
            _requests.Enqueue(new Request(slide.Window, slide.DocumentKey, forward, Environment.TickCount64));
            Monitor.Pulse(_requests);
        }
    }

    private void Run()
    {
        using var client = _createClient();
        WpsSlide? current = null;
        int missing = 0;
        int wait = 0;
        while (!_stopped)
        {
            Request? request;
            lock (_requests)
            {
                if (!_stopped && _requests.Count == 0 && wait > 0)
                {
                    Monitor.Wait(_requests, wait);
                }

                if (_stopped) return;
                request = _requests.TryDequeue(out var command) ? command : null;
            }

            WpsSlide? observed;
            bool failed = false;
            bool sending = false;
            try
            {
                if (request is { } r && current?.Window == r.Window && current.DocumentKey == r.Document
                    && Environment.TickCount64 - r.Created < 750)
                {
                    sending = true;
                    bool sent = r.Forward is bool forward
                        ? client.Step(r.Window, forward)
                        : client.Exit(r.Window);
                    sending = false;
                    if (!sent) CommandFailed?.Invoke(this, EventArgs.Empty);
                }

                observed = client.Read();
            }
            catch (Exception ex)
            {
                // Never replay a failed command: WPS may already have advanced.
                Debug.WriteLine($"WPS automation unavailable: 0x{ex.HResult:X8}");
                if (sending) CommandFailed?.Invoke(this, EventArgs.Empty);
                observed = null;
                failed = true;
            }

            if (_stopped) return;
            if (observed is null && current is not null)
            {
                // Transitions and busy COM servers can briefly hide the view.
                // Keep the same lesson through such gaps while its HWND is valid.
                missing++;
                if (missing < 3 || (failed && IsWindow(current.Window)))
                {
                    wait = missing < 3 ? 120 : 500;
                    continue;
                }
            }

            missing = 0;
            wait = observed is null ? 1000 : 120;
            if (current != observed)
            {
                current = observed;
                Changed?.Invoke(this, current);
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindow(nint hwnd);

    public void Dispose()
    {
        lock (_requests)
        {
            _stopped = true;
            _requests.Clear();
            Monitor.Pulse(_requests);
        }
    }
}
