using System.Diagnostics;
using System.Windows.Threading;

namespace ClearStart;

internal enum NetworkKind
{
    /// <summary>Not connected to any network.</summary>
    None,
    Wired,
    WiFi,
    Cellular,
    /// <summary>Connected through something else (a tunnel, a tethered phone).</summary>
    Other,
}

/// <summary>What the network glyph on the taskbar shows.</summary>
/// <param name="Internet">False when connected to a network that has no way out to the internet.</param>
/// <param name="Name">The network's name as Windows shows it ("Network 3", a Wi-Fi name).</param>
/// <param name="Bars">Wi-Fi signal strength, 0 to 5.</param>
internal sealed record NetworkState(NetworkKind Kind, bool Internet, string Name, int Bars)
{
    public static readonly NetworkState Disconnected = new(NetworkKind.None, false, "", 0);

    /// <summary>Connected to a network that does not reach the internet, or not yet: Windows' probe can take seconds.</summary>
    public bool LinkWithoutInternet => Kind != NetworkKind.None && !Internet;

    /// <summary>The character in the Segoe icon font for this state.</summary>
    public string Glyph => Kind switch
    {
        NetworkKind.None => "\uF384",                         // globe with a "no" sign
        NetworkKind.Wired => Internet ? "\uE839" : "\uEB56",  // PC with a cable; the same with a warning
        NetworkKind.WiFi when !Internet => "\uEB63",          // Wi-Fi with a warning
        NetworkKind.WiFi => Bars switch
        {
            <= 1 => "\uE872",
            2 => "\uE873",
            3 => "\uE874",
            _ => "\uE701",
        },
        NetworkKind.Cellular => "\uE870",                     // signal bars
        _ => "\uE774",                                        // globe
    };

    public string Description
    {
        get
        {
            if (Kind == NetworkKind.None) return "Not connected to a network";
            string kind = Kind switch
            {
                NetworkKind.Wired => "Wired network",
                NetworkKind.WiFi => "Wi-Fi",
                NetworkKind.Cellular => "Mobile network",
                _ => "Network",
            };
            string name = Name.Length > 0 ? $"{kind} ({Name})" : kind;
            return name + (Internet ? ": connected" : ": no internet");
        }
    }
}

/// <summary>Where word of a change in the network comes from: Windows in the app, a stand-in in the checks.</summary>
internal interface INetworkNews
{
    /// <summary>
    /// Starts listening. <paramref name="heard"/> may be called on any thread, and several times for one change.
    /// Says whether every change the glyph shows will be announced.
    /// </summary>
    bool Listen(Action heard);

    /// <summary>Stops listening, for good.</summary>
    void Stop();
}

/// <summary>The waits of a <see cref="NetworkWatcher"/>.</summary>
/// <param name="Settle">How long the news must be quiet before a look: one change brings several announcements.</param>
/// <param name="MostSettle">The longest a look waits after the first announcement, however long the news goes on.</param>
/// <param name="FollowUps">
/// The waits between the looks that follow a change. The first look again after a short wait, as what Windows says
/// can lag a moment behind its announcement. The rest are taken only while there is a link but no internet: Windows
/// tells that a network reaches the internet only once its probe of the internet has answered, seconds later.
/// </param>
/// <param name="OnWiFi">How often to look on Wi-Fi, where the signal strength changes unannounced.</param>
/// <param name="Backup">How often to look otherwise, in case an announcement was missed.</param>
internal sealed record NetworkPace(TimeSpan Settle, TimeSpan MostSettle, TimeSpan[] FollowUps, TimeSpan OnWiFi, TimeSpan Backup)
{
    public static readonly NetworkPace Windows = new(
        Settle: TimeSpan.FromMilliseconds(500),
        MostSettle: TimeSpan.FromMilliseconds(1500),
        FollowUps: [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(32)],
        OnWiFi: TimeSpan.FromSeconds(30),
        Backup: TimeSpan.FromMinutes(1));
}

/// <summary>
/// Keeps track of how this PC is connected: by cable, by Wi-Fi, or not at all. It looks when Windows announces a
/// change, once the announcements have settled, and looks again shortly after. A slow timer also looks, in case an
/// announcement was missed; on Wi-Fi it is what keeps the signal strength current.
/// </summary>
internal sealed class NetworkWatcher : IDisposable
{
    private enum Why { Start, Told, FollowUp, Timer }

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly INetworkNews _news;
    private readonly Func<NetworkState> _read;
    private readonly NetworkPace _pace;
    private readonly DispatcherTimer _settle;
    private readonly DispatcherTimer _followUp;
    private readonly DispatcherTimer _timer;
    /// <summary>
    /// Wakes the looker. Asking Windows can take a moment, so it is not done on the UI thread, and it is always done
    /// on one thread of its own, which sleeps in between. The thread pool lets its threads go after some seconds
    /// without work, so a look a minute after the last started new ones each time.
    /// </summary>
    private readonly AutoResetEvent _lookNow = new(false);
    private Why _lookWhy;

    /// <summary>1 while word of a change is on its way to the UI thread: a burst of announcements sends one.</summary>
    private int _posted;
    /// <summary>News that no look has answered yet, and when the first of it came.</summary>
    private bool _told;
    private long _firstTold;
    private bool _reading;
    /// <summary>Which of the follow-up waits runs now, or -1.</summary>
    private int _followUps = -1;
    /// <summary>Whether Windows announces every change the glyph shows.</summary>
    private bool _complete;
    private bool _started;
    private bool _disposed;

    public NetworkWatcher(INetworkNews news, Func<NetworkState> read, NetworkPace pace)
    {
        _news = news;
        _read = read;
        _pace = pace;
        _settle = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            Look(Why.Told);
        };
        _followUp = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        // A follow-up that falls during another look waits one more turn rather than being lost.
        _followUp.Tick += (_, _) =>
        {
            if (Look(Why.FollowUp)) _followUp.Stop();
        };
        _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = pace.OnWiFi };
        _timer.Tick += (_, _) => Look(Why.Timer);
    }

    public NetworkState State { get; private set; } = NetworkState.Disconnected;

    /// <summary>Raised on the UI thread when the state changed.</summary>
    public event Action? Changed;

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        new Thread(Looker) { IsBackground = true, Name = "Network looks" }.Start();
        _complete = _news.Listen(LookSoon);
        SetPace();
        _timer.Start();
        Look(Why.Start);
    }

    /// <summary>
    /// Something may have changed: Windows said so, or the PC woke. Looks once the news has settled, and within
    /// <see cref="NetworkPace.MostSettle"/> however long it goes on. Any thread.
    /// </summary>
    public void LookSoon()
    {
        if (Interlocked.Exchange(ref _posted, 1) == 0) _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Told));
    }

    /// <summary>Looks synchronously for the self-test and screenshot capture.</summary>
    public void ReadNow() => Apply(_read(), Why.Start);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _settle.Stop();
        _followUp.Stop();
        _timer.Stop();
        if (_started)
        {
            _news.Stop();
            // The looker wakes, sees it is done with, and lets the event go. A look asked for just before this may
            // have woken it already: then it has seen the stop, and it and the event are gone, with no one to wake.
            try
            {
                _lookNow.Set();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        else
        {
            _lookNow.Dispose();
        }
    }

    private void Told()
    {
        // First, so that news coming while this runs is sent again.
        Volatile.Write(ref _posted, 0);
        if (_disposed || !_started) return;
        if (!_told) _firstTold = Stopwatch.GetTimestamp();
        _told = true;
        // During a look, what it finds may already be out of date: one more look follows it.
        if (!_reading) Settle();
    }

    /// <summary>Puts the look off until the news has been quiet for a moment, but not past the longest wait.</summary>
    private void Settle()
    {
        var wait = _pace.MostSettle - Stopwatch.GetElapsedTime(_firstTold);
        if (wait > _pace.Settle) wait = _pace.Settle;
        if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
        _settle.Stop();
        _settle.Interval = wait;
        _settle.Start();
    }

    /// <summary>Has the looker look, unless a look is under way.</summary>
    private bool Look(Why why)
    {
        if (_disposed || _reading) return false;
        // While news waits to settle, its look is coming: the timers do not look in the middle of a change.
        if (_told && why != Why.Told) return false;
        _told = false;
        _reading = true;
        _lookWhy = why;
        _lookNow.Set();
        return true;
    }

    private void Looker()
    {
        try
        {
            while (true)
            {
                _lookNow.WaitOne();
                if (Volatile.Read(ref _disposed)) return;
                var why = _lookWhy;
                NetworkState? state = null;
                try
                {
                    state = _read();
                }
                catch (Exception ex)
                {
                    Log.Warn("Could not read the network state: " + ex.Message);
                }
                _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Looked(state, why)));
            }
        }
        finally
        {
            _lookNow.Dispose();
        }
    }

    private void Looked(NetworkState? state, Why why)
    {
        _reading = false;
        if (_disposed) return;
        bool changed = state != null && Apply(state, why);
        if (_told)
        {
            Settle();
            return;
        }

        if (why == Why.Told || changed)
        {
            FollowUp(0);
        }
        else if (why == Why.FollowUp)
        {
            if (State.LinkWithoutInternet) FollowUp(_followUps + 1);
            else _followUps = -1;
        }
        // A timed look that found nothing new leaves any follow-ups as they are.
    }

    private void FollowUp(int which)
    {
        _followUp.Stop();
        if (which >= _pace.FollowUps.Length)
        {
            _followUps = -1;
            return;
        }
        _followUps = which;
        _followUp.Interval = _pace.FollowUps[which];
        _followUp.Start();
    }

    private bool Apply(NetworkState state, Why why)
    {
        if (state == State) return false;
        // Found by the timer when Windows should have announced it: worth knowing if it happens at all.
        bool unannounced = why == Why.Timer && _complete && state with { Bars = State.Bars } != State;
        State = state;
        SetPace();
        Log.Info("Network: " + state.Description + (unannounced ? " (found by the timed look, not announced)" : ""));
        Changed?.Invoke();
        return true;
    }

    /// <summary>The short time between timed looks only where the timer is needed: on Wi-Fi, or without every announcement.</summary>
    private void SetPace()
    {
        var pace = !_complete || State.Kind == NetworkKind.WiFi ? _pace.OnWiFi : _pace.Backup;
        if (_timer.Interval != pace) _timer.Interval = pace;
    }
}
