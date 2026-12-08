using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;

namespace ClearStart;

/// <summary>
/// Keeps WPF's reports to screen readers from holding up the bars and the menus.
///
/// While any program on the PC listens for UI Automation events (a screen reader, and plenty of ordinary tools
/// besides), WPF ends each layout pass by walking the window's tree of automation peers and reporting what changed.
/// A part it meets for the first time counts as changed in every way: its name, its status and whether it is
/// enabled each "changed" from nothing, and it was "added" to its parent. That is about four reports a part, each
/// one a call out of the process. The settings window has some 440 parts, and opening it kept this thread busy for
/// about 0.8 s.
///
/// Nobody needs those reports: a listener hears from Windows that a window opened, and from WPF that something was
/// added to one, and asks for what it wants to know. So, just before WPF's walk,
///
///  - a window seen for the first time has its whole tree listed, from the top down, and
///  - a part added to a window after that is given its peer,
///
/// and either way the part's values are put where WPF keeps the ones it last reported. WPF then finds nothing to
/// say about a part merely because it is new. It still reports a part added later as added, and every later change
/// to any part, as it always did. What a screen reader can ask for is untouched.
///
/// WPF has no public way to do this: the last-reported values are private fields of AutomationPeer. ClearStart is
/// installed with its own copy of WPF, so they cannot change under a copy that is in use, and the self-test fails
/// when a newer WPF no longer has them. Without them nothing is done here, and WPF reports as it always did.
/// </summary>
internal sealed class PeerPrimer : IDisposable
{
    // Where WPF keeps the values it last reported for a part.
    private static readonly FieldInfo? Status = Kept("_itemStatus", typeof(string));
    private static readonly FieldInfo? Name = Kept("_name", typeof(string));
    private static readonly FieldInfo? Offscreen = Kept("_isOffscreen", typeof(bool));
    private static readonly FieldInfo? Enabled = Kept("_isEnabled", typeof(bool));

    // Deeper than any of ClearStart's windows goes: only a guard against a tree with no end.
    private const int Deepest = 250;

    // LayoutUpdated comes to every element of the thread, in a window or not, at the end of each layout pass and
    // before WPF's walk.
    private readonly FrameworkElement _probe = new();
    private readonly Action<string> _report;
    // The windows whose trees have been listed, each for as long as its peer lives.
    private readonly ConditionalWeakTable<AutomationPeer, object> _listed = new();
    private readonly List<AutomationPeer> _made = new();
    private bool _said;

    /// <summary>Whether this WPF keeps its last-reported values where they are looked for.</summary>
    internal static bool CanWork => Status != null && Name != null && Offscreen != null && Enabled != null;

    /// <summary>Starts with the thread it is made on. Made before the first window, it sees every part first.</summary>
    /// <param name="report">Where a line goes; the log, unless a test wants to read it.</param>
    public PeerPrimer(Action<string>? report = null)
    {
        _report = report ?? Log.Info;
        if (CanWork)
        {
            _probe.LayoutUpdated += OnLayoutUpdated;
        }
        else
        {
            _report("This WPF keeps what it told screen readers somewhere else: new windows are reported the slow way");
        }
    }

    private static FieldInfo? Kept(string name, Type type)
    {
        var field = typeof(AutomationPeer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        return field?.FieldType == type ? field : null;
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        // WPF reports nothing while nobody listens, so there is nothing to spare it.
        if (!AutomationPeer.ListenerExists(AutomationEvents.PropertyChanged) &&
            !AutomationPeer.ListenerExists(AutomationEvents.StructureChanged))
        {
            return;
        }

        if (!_said)
        {
            _said = true;
            _report("A program is listening for screen-reader events: new parts are listed ahead of WPF's reports");
        }

        try
        {
            Ahead();
        }
        catch (Exception ex)
        {
            // A part that cannot say what it is. WPF's own walk asks it the same things next, and is the place for
            // that to show; here it only means no more is done ahead of it.
            _probe.LayoutUpdated -= OnLayoutUpdated;
            Log.Warn($"Listing parts ahead of WPF's reports stopped: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Does for every window of this thread what WPF's walk would otherwise report on.</summary>
    internal void Ahead()
    {
        foreach (PresentationSource source in PresentationSource.CurrentSources)
        {
            // Every thread's windows are in that list, and only this thread's can be asked anything.
            if (!source.CheckAccess() || source.IsDisposed || source.RootVisual is not UIElement root) continue;
            // WPF gives a window its peer itself once somebody listens, and walks no window without one.
            if (UIElementAutomationPeer.FromElement(root) is not { } top) continue;

            if (_listed.TryGetValue(top, out _))
            {
                Prime(root);
            }
            else
            {
                _listed.Add(top, top);
                List(top, 0);
            }
        }
    }

    /// <summary>
    /// Lists everything under a peer. From the top down, because a part learns which window it is in from its parent
    /// as the parent lists it. WPF's walk goes no further into a part whose list it finds made.
    /// </summary>
    internal static void List(AutomationPeer peer, int depth)
    {
        Record(peer);
        if (depth >= Deepest || peer.GetChildren() is not { } children) return;
        for (int i = 0; i < children.Count; i++) List(children[i], depth + 1);
    }

    /// <summary>
    /// Gives a peer to each part of a window that has none yet. Its parent's list is left alone: WPF finds the part
    /// missing from it and reports it as added, which is the one report a listener needs.
    /// </summary>
    internal void Prime(UIElement root)
    {
        Make(root, 0);
        // Only once all are made: a part named by another part asks for that one's peer, which would make it
        // then and there, and leave it looking like one that was here before.
        foreach (var peer in _made) Record(peer);
        _made.Clear();
    }

    private void Make(DependencyObject at, int depth)
    {
        int count = VisualTreeHelper.GetChildrenCount(at);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(at, i);
            if (child is UIElement part && UIElementAutomationPeer.FromElement(part) == null &&
                UIElementAutomationPeer.CreatePeerForElement(part) is { } peer)
            {
                _made.Add(peer);
            }
            if (depth < Deepest) Make(child, depth + 1);
        }
    }

    /// <summary>Puts a part's values where WPF keeps the ones it last reported, so that it has none to report.</summary>
    private static void Record(AutomationPeer peer)
    {
        Status!.SetValue(peer, peer.GetItemStatus());
        Name!.SetValue(peer, peer.GetName());
        Offscreen!.SetValue(peer, peer.IsOffscreen());
        Enabled!.SetValue(peer, peer.IsEnabled());
    }

    /// <summary>What WPF holds as last reported for a part: for tests.</summary>
    internal static (string? Name, bool Enabled) Recorded(AutomationPeer peer) =>
        ((string?)Name!.GetValue(peer), (bool)Enabled!.GetValue(peer)!);

    public void Dispose() => _probe.LayoutUpdated -= OnLayoutUpdated;
}
