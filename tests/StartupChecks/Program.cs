using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using ClearStart;
using ManagedShell.ShellFolders;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        // Nothing here is shown: the controls never acquire a window handle. No ClearStart host, Explorer hooks,
        // settings files or screenshots. One check writes files in a folder of its own under the temp folder.
        try
        {
            LazyPins();
            Together();
            EmptyAndLatePins();
            FallbackAndReuse();
            AnimationAndDetach();
            SharedResolution();
            ClockTurns();
            WholeFiles();
            WaitsNamed();
            NetworkLooks();
        }
        catch (Exception ex)
        {
            // Said here and counted as a failure. Left to Windows, a failed check ends as a crashed program, and
            // on a PC with a debugger installed that brings up a dialog on the desktop.
            Console.WriteLine("FAIL: " + ex);
            return 1;
        }
        Console.WriteLine("PASS: lazy pins, taskbar icon priority, grouped reveal, fallback/rebinding, animation and disposal, shared pin resolution, clock turns, whole-file saves, waits named, network looks");
        return 0;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void WholeFiles()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ClearStart.StartupChecks." + Environment.ProcessId);
        Directory.CreateDirectory(folder);
        try
        {
            string file = Path.Combine(folder, "settings.json");
            string beside = file + ".tmp";
            string text = "{\n  \"name\": \"" + new string('x', 20_000) + " é ✓\"\n}";

            WholeFile.Write(file, text);
            string plain = Path.Combine(folder, "plain.json");
            File.WriteAllText(plain, text);
            Check(File.ReadAllBytes(file).AsSpan().SequenceEqual(File.ReadAllBytes(plain)), "A file saved whole must hold the bytes a plain save writes");
            WholeFile.Write(file, text + "2");
            Check(File.ReadAllText(file) == text + "2" && !File.Exists(beside), "A save must replace the file and leave nothing beside it");

            // A reader that lets the file be written but not replaced: the save goes into the file itself.
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                WholeFile.Write(file, text + "3");
            }
            Check(File.ReadAllText(file) == text + "3" && !File.Exists(beside), "A file that cannot be replaced must be written in place");

            // A program that lets nobody near the file: the save fails as it always did, and the file is whole.
            bool heard = false;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try
                {
                    WholeFile.Write(file, text + "4");
                }
                catch (IOException)
                {
                    heard = true;
                }
            }
            Check(heard && File.ReadAllText(file) == text + "3" && !File.Exists(beside), "A save that cannot be made must leave the file whole and say so");

            // No file can be made beside it (here: a folder has that name): the save goes into the file itself.
            Directory.CreateDirectory(beside);
            WholeFile.Write(file, text + "5");
            Check(File.ReadAllText(file) == text + "5" && Directory.Exists(beside), "Where no file can be made beside it, the file must be written in place");
            Directory.Delete(beside);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A virus scanner can hold a file a moment longer. Leaving a folder in the temp folder must not
                // fail the checks, or hide what one of them found.
            }
        }
    }

    /// <summary>
    /// The line UiWatch writes when this thread did not answer must say what the thread was at: the step it named,
    /// the window message it was answering, and whose window it was waiting on.
    /// </summary>
    private static void WaitsNamed()
    {
        var lines = new List<string>();
        var watch = new UiWatch(Dispatcher.CurrentDispatcher, TimeSpan.FromMilliseconds(100), line =>
        {
            lock (lines) lines.Add(line);
        });
        try
        {
            Pump(300);
            Named("; meanwhile: a step of the checks", () =>
            {
                using (UiStep.Begin("a step of the checks")) Thread.Sleep(900);
            });
            Named("; meanwhile: a taskbar's window message 0x001A", () =>
            {
                int before = UiStep.EnterMessage(0x001A);
                Thread.Sleep(900);
                UiStep.LeaveMessage(before);
            });
            Check(UiStep.Now == null, "A step that has ended must no longer be named");

            // A message sent to a window of another thread, which takes it late: what docking a bar does to Explorer.
            // The window is one for messages only, which cannot be shown.
            Named("; meanwhile: a step of the checks, waiting for a message it sent to be taken by ClearStart itself", () =>
            {
                IntPtr window = IntPtr.Zero;
                using var made = new ManualResetEventSlim();
                using var sent = new ManualResetEventSlim();
                var owner = new Thread(() =>
                {
                    window = CreateWindowExW(0, "STATIC", "", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    made.Set();
                    Thread.Sleep(900);
                    while (!sent.IsSet)
                    {
                        PeekMessageW(out _, IntPtr.Zero, 0, 0, 1 /* PM_REMOVE */);
                        Thread.Sleep(5);
                    }
                    DestroyWindow(window);
                }) { IsBackground = true };
                owner.Start();
                made.Wait();
                Check(window != IntPtr.Zero, "The checks could not make a window for messages");
                using (UiStep.Begin("a step of the checks")) SendMessageW(window, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
                sent.Set();
                owner.Join();
            });

            // Nothing is written while the answers come in time. A PC busy with other work can hold a thread up
            // for longer than the short limit used here with nothing hung, so this too gets three goes.
            string[] stray = [];
            for (int go = 0; go < 3; go++)
            {
                lock (lines) lines.Clear();
                Pump(700);
                lock (lines) stray = lines.ToArray();
                if (stray.Length == 0) break;
            }
            Check(stray.Length == 0, "A thread that answers in time must not be written down: " + string.Join(" | ", stray));
        }
        finally
        {
            watch.Dispose();
        }

        // The watching thread has to look while this one stands still, which on a PC busy with other work it can
        // miss: so each wait gets three goes.
        void Named(string words, Action wait)
        {
            string[] written = [];
            for (int go = 0; go < 3; go++)
            {
                lock (lines) lines.Clear();
                wait();
                Pump(300);
                lock (lines) written = lines.ToArray();
                if (written.Any(line => line.StartsWith("The bars did not answer for ", StringComparison.Ordinal) && line.Contains(words, StringComparison.Ordinal))) return;
            }
            Check(false, $"A wait must be written down with \"{words}\"; written: " + string.Join(" | ", written));
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string name, int style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out Message message, IntPtr window, int first, int last, int remove);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr window);

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Window;
        public int Number;
        public IntPtr WParam;
        public IntPtr LParam;
        public int Time;
        public int X;
        public int Y;
        public int Private;
    }

    private static void ClockTurns()
    {
        var after = TimeSpan.FromMilliseconds(20);
        var day = new DateTime(2026, 12, 11, 23, 59, 0, DateTimeKind.Local);
        Check(ClockPace.Until(day.AddSeconds(10.25), seconds: false) == TimeSpan.FromSeconds(49.75) + after,
            "A clock without seconds must look again just after the next minute");
        Check(ClockPace.Until(day.AddSeconds(59.999), seconds: false) == TimeSpan.FromMilliseconds(1) + after,
            "A clock looked at just before the minute must look again just after it");
        Check(ClockPace.Until(day, seconds: false) == TimeSpan.FromMinutes(1) + after,
            "A clock looked at on the minute must wait for the next one, not look again at once");
        Check(ClockPace.Until(day.AddSeconds(10.25), seconds: true) == TimeSpan.FromSeconds(0.75) + after,
            "A clock with seconds must look again just after the next second");
        // Whenever it is looked at, the wait is real and the turn is not passed over.
        for (var now = day; now < day.AddMinutes(2); now = now.AddMilliseconds(37))
        {
            foreach (bool seconds in new[] { false, true })
            {
                var wait = ClockPace.Until(now, seconds);
                var most = (seconds ? TimeSpan.FromSeconds(1) : TimeSpan.FromMinutes(1)) + after;
                Check(wait > after && wait <= most, $"The clock's wait at {now:HH:mm:ss.fff} was {wait}");
                var then = now + wait - after;
                Check(then.Millisecond == 0 && (seconds || then.Second == 0), $"The clock's wait at {now:HH:mm:ss.fff} did not end on the turn");
            }
        }
    }

    /// <summary>
    /// The network glyph follows Windows' word of a change at once, and with few looks: one soon after news, one for
    /// a burst of it, one more for news during a look, follow-ups until a new link reaches the internet, the timed
    /// look still, all of them on one thread, and nothing once stopped. Windows' announcements and the look itself
    /// are stand-ins here.
    /// </summary>
    private static void NetworkLooks()
    {
        var wired = new NetworkState(NetworkKind.Wired, true, "Network", 0);
        var noInternet = wired with { Internet = false };
        var wifi = new NetworkState(NetworkKind.WiFi, true, "Wi-Fi", 3);
        var none = NetworkState.Disconnected;
        var hour = TimeSpan.FromHours(1);
        static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);
        NetworkPace Pace(int[] followUps, TimeSpan? backup = null, TimeSpan? onWiFi = null) =>
            new(Ms(60), Ms(1000), followUps.Select(Ms).ToArray(), onWiFi ?? hour, backup ?? hour);

        // As Windows has them: a look within two seconds of the news, the first follow-up soon after, follow-ups for
        // as long as Windows' probe of the internet can take, and a missed announcement put right within a minute.
        var real = NetworkPace.Windows;
        Check(real.Settle <= real.MostSettle && real.MostSettle <= TimeSpan.FromSeconds(1.5) && real.FollowUps[0] <= TimeSpan.FromSeconds(2)
            && real.FollowUps.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait) >= TimeSpan.FromSeconds(30) && real.Backup <= TimeSpan.FromMinutes(1),
            "The network's waits must keep the glyph within a second or two of the news");

        // News is looked at at once, and once more shortly after; then all is quiet.
        {
            var news = new FakeNetworkNews();
            var looks = new FakeLooks(wired);
            using var watcher = new NetworkWatcher(news, looks.Read, Pace([300]));
            int changed = 0;
            watcher.Changed += () => changed++;
            watcher.Start();
            Pump(800);
            Check(watcher.State == wired && changed == 1 && looks.Count == 2, $"The first look and its follow-up must be all at start: {looks.Count} looks");

            looks.Next = none;
            var told = Stopwatch.StartNew();
            news.Tell();
            Check(PumpUntil(() => watcher.State == none, 3000) && told.ElapsedMilliseconds < 600,
                $"News of a change must be looked at within a moment; it took {told.ElapsedMilliseconds} ms");
            Pump(800);
            Check(looks.Count == 4 && changed == 2, $"News must bring one look and one follow-up: {looks.Count - 2} looks");
            Check(looks.Threads.Count == 1 && !looks.Threads.Contains(Environment.CurrentManagedThreadId),
                $"Every look must be made on the one thread kept for it, not the UI thread: {looks.Threads.Count} threads");
        }

        // A burst of news, from Windows' threads and this one, is one look.
        {
            var news = new FakeNetworkNews();
            var looks = new FakeLooks(wired);
            using var watcher = new NetworkWatcher(news, looks.Read, Pace([5000]));
            watcher.Start();
            Pump(300);
            var burst = new Thread(() =>
            {
                for (int i = 0; i < 20; i++)
                {
                    news.Tell();
                    Thread.Sleep(5);
                }
            });
            burst.Start();
            for (int i = 0; i < 50; i++) news.Tell();
            PumpUntil(() => !burst.IsAlive, 5000);
            Pump(1200);
            Check(looks.Count == 2, $"A burst of news must bring one look, not {looks.Count - 1}");
        }

        // News during a look brings exactly one more, and the glyph shows what that one found.
        {
            var news = new FakeNetworkNews();
            var looks = new FakeLooks(wired);
            using var watcher = new NetworkWatcher(news, looks.Read, Pace([5000]));
            watcher.Start();
            Pump(300);
            var hold = new ManualResetEventSlim(false);
            looks.Hold = hold;
            looks.Next = noInternet;
            news.Tell();
            Check(PumpUntil(() => looks.Held == 1, 3000), "A look must start after news");
            looks.Hold = null;
            looks.Next = none;
            for (int i = 0; i < 10; i++)
            {
                news.Tell();
                Pump(20);
            }
            Check(looks.Count == 2, "No look may start while one is under way");
            hold.Set();
            Check(PumpUntil(() => watcher.State == none, 3000), "News during a look must bring one more look, and show what it found");
            Pump(600);
            Check(looks.Count == 3, $"News during a look must bring exactly one more look, not {looks.Count - 2}");
        }

        // A link that reaches the internet only after Windows' probe: the follow-ups see it with no news, then stop.
        {
            var news = new FakeNetworkNews();
            var looks = new FakeLooks(none);
            using var watcher = new NetworkWatcher(news, looks.Read, Pace([150, 300, 450]));
            watcher.Start();
            Pump(300);
            looks.Next = noInternet;
            news.Tell();
            Check(PumpUntil(() => watcher.State == noInternet, 3000), "A new link must be shown");
            looks.Next = wired;
            var since = Stopwatch.StartNew();
            Check(PumpUntil(() => watcher.State == wired, 3000) && since.ElapsedMilliseconds < 700,
                $"The internet coming after the link must be seen by the first follow-up; it took {since.ElapsedMilliseconds} ms");
            int seen = looks.Count;
            Pump(1500);
            Check(looks.Count == seen + 1, $"With the internet there, one follow-up and no more: {looks.Count - seen}");
        }
        {
            var news = new FakeNetworkNews();
            var looks = new FakeLooks(none);
            using var watcher = new NetworkWatcher(news, looks.Read, Pace([150, 300, 450]));
            watcher.Start();
            Pump(300);
            looks.Next = noInternet;
            news.Tell();
            Pump(2500);
            Check(looks.Count == 5, $"A link that never reaches the internet must have the three follow-ups and no more: {looks.Count - 2}");
        }

        // The timed look, with no news: slow where Windows announces everything, on Wi-Fi, or without every announcement.
        foreach (var (what, news, state, pace) in new[]
        {
            ("a missed announcement", new FakeNetworkNews(), wired, Pace([5000], backup: Ms(150))),
            ("Wi-Fi", new FakeNetworkNews(), wifi, Pace([5000], onWiFi: Ms(150))),
            ("missing announcements", new FakeNetworkNews(complete: false), wired, Pace([5000], onWiFi: Ms(150))),
        })
        {
            var looks = new FakeLooks(state);
            using var watcher = new NetworkWatcher(news, looks.Read, pace);
            watcher.Start();
            Pump(1000);
            Check(looks.Count >= 4, $"The timer must look for {what}: {looks.Count - 1} timed looks");
        }

        // Stopped: Windows is no longer listened to, a look under way is not shown, and nothing looks again.
        {
            var news = new FakeNetworkNews();
            var looks = new FakeLooks(wired);
            var watcher = new NetworkWatcher(news, looks.Read, Pace([150], backup: Ms(200)));
            int changed = 0;
            watcher.Changed += () => changed++;
            watcher.Start();
            Pump(500);
            var hold = new ManualResetEventSlim(false);
            looks.Hold = hold;
            looks.Next = none;
            news.Tell();
            Check(PumpUntil(() => looks.Held == 1, 3000), "A look must start after news");
            watcher.Dispose();
            Check(news.Stops == 1 && !news.Listening, "Stopping the watcher must stop listening to Windows");
            looks.Hold = null;
            hold.Set();
            int after = looks.Count;
            watcher.LookSoon();
            Pump(800);
            Check(looks.Count == after && watcher.State == wired && changed == 1,
                $"A stopped watcher must not look or change: {looks.Count - after} looks, {changed} changes");
            Check(looks.LastThread is { } looker && looker.Join(3000), "A stopped watcher's looking thread must end");
        }
        {
            // Stopped while it waits, the usual case.
            var looks = new FakeLooks(wired);
            var watcher = new NetworkWatcher(new FakeNetworkNews(), looks.Read, Pace([150]));
            watcher.Start();
            Pump(500);
            watcher.Dispose();
            Check(looks.LastThread is { } looker && looker.Join(3000), "A stopped watcher's looking thread must end while it waits");
        }
    }

    private sealed class FakeNetworkNews(bool complete = true) : INetworkNews
    {
        private volatile Action? _heard;

        public int Stops { get; private set; }

        public bool Listening => _heard != null;

        public bool Listen(Action heard)
        {
            _heard = heard;
            return complete;
        }

        public void Stop()
        {
            Stops++;
            _heard = null;
        }

        public void Tell() => _heard?.Invoke();
    }

    /// <summary>The look at the network: counts the looks, answers what it is told, and can be held up.</summary>
    private sealed class FakeLooks(NetworkState first)
    {
        private int _count;
        private int _held;

        public volatile NetworkState Next = first;
        public volatile ManualResetEventSlim? Hold;

        public int Count => Volatile.Read(ref _count);

        public int Held => Volatile.Read(ref _held);

        /// <summary>The managed ids of the threads the looks were made on. Read once the looks are done.</summary>
        public HashSet<int> Threads { get; } = [];

        public volatile Thread? LastThread;

        public NetworkState Read()
        {
            lock (Threads) Threads.Add(Environment.CurrentManagedThreadId);
            LastThread = Thread.CurrentThread;
            Interlocked.Increment(ref _count);
            var answer = Next;
            if (Hold is { } hold)
            {
                Interlocked.Increment(ref _held);
                hold.Wait(10_000);
                Interlocked.Decrement(ref _held);
            }
            return answer;
        }
    }

    private static bool PumpUntil(Func<bool> done, int milliseconds)
    {
        var wait = Stopwatch.StartNew();
        while (!done())
        {
            if (wait.ElapsedMilliseconds > milliseconds) return false;
            Pump(5);
        }
        return true;
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static ImageSource Icon()
    {
        var icon = new DrawingImage(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        icon.Freeze();
        return icon;
    }

    private static void LazyPins()
    {
        Settings.Current.Taskbar.Pinned = ["task-a", "task-b", "task-a", ""];
        Settings.Current.StartMenu.Pinned = ["menu-old"];
        var pins = new PinStore();
        pins.Reload();
        Check(pins.Taskbar.Count == 2 && ShellItem.Created.Count == 2, "Startup must not construct Start-menu shell items");
        Check(ShellItem.LargeReads == 2 && ShellItem.ExtraLargeReads == 0, "Only taskbar-sized icons should be prefetched");
        Check(ShellItem.IdListReads == 2 && ShellItem.IconsAskedBeforeIdList == 0,
            "A taskbar pin's id list must be read before its icon is asked for, or the icon waits for the UI thread");
        pins.PinToTaskbar("task-c");
        pins.UnpinFromTaskbar("task-a");
        Check(!ShellItem.Created.Contains("menu-old"), "Saving taskbar pins must not load Start pins");
        Settings.Current.StartMenu.Pinned = ["menu-new"];
        pins.Reload();
        var start = pins.Start;
        Check(((PinnedItem)start.Single()).Path == "menu-new", "First access must use the current settings");
        pins.PinToStart("menu-added");
        Check(Settings.Current.StartMenu.Pinned.SequenceEqual(["menu-new", "menu-added"]), "Pinning must preserve deferred pins");
        Settings.Current.StartMenu.Pinned = ["menu-reloaded"];
        pins.Reload();
        Check(ReferenceEquals(start, pins.Start) && ((PinnedItem)start.Single()).Path == "menu-reloaded", "Reload must retain the bound collection");
        Check(ShellItem.ExtraLargeReads == 0, "Start icons must remain demand-loaded");
    }

    private static void Together()
    {
        using var reveal = new PinnedIconReveal(false, false);
        var first = new Image { Source = Icon() };
        var second = new Image();
        reveal.Add(first, 0);
        reveal.Add(second, 1);
        reveal.Seal();
        Pump(120);
        Check(!reveal.Finished && first.Opacity == 0 && second.Opacity == 0, "An early icon must wait for its group");
        second.Source = Icon();
        Pump(120);
        Check(reveal.Finished && first.Opacity == 1 && second.Opacity == 1, "Ready icons must be revealed together");
        Check(!first.HasAnimatedProperties && !second.HasAnimatedProperties, "Off must not animate");
    }

    private static void FallbackAndReuse()
    {
        // Exercise the same template source precedence as the real app, including reuse for an unpinned window.
        var template = (DataTemplate)XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Image x:Name="Icon" Source="{Binding First.Icon}"/>
              <DataTemplate.Triggers><DataTrigger Binding="{Binding IsPinned}" Value="True">
                <Setter TargetName="Icon" Property="Source" Value="{Binding Pin.Item.LargeIcon}"/>
              </DataTrigger></DataTemplate.Triggers>
            </DataTemplate>
            """);
        var presenter = new ContentPresenter { ContentTemplate = template, Content = new ButtonData(true, null) };
        presenter.Measure(new Size(100, 100));
        presenter.Arrange(new Rect(0, 0, 100, 100));
        var image = (Image)template.FindName("Icon", presenter);
        using var reveal = new PinnedIconReveal(false, false);
        reveal.Add(image, 0);
        reveal.Seal();
        Pump(2200);
        Check(reveal.Finished && image.Source != null && image.Opacity == 1, "A missing icon must not leave the group hidden");
        reveal.Remove(image);
        var runningIcon = Icon();
        presenter.Content = new ButtonData(false, runningIcon);
        Pump(120);
        presenter.UpdateLayout();
        var reused = (Image)template.FindName("Icon", presenter);
        Check(ReferenceEquals(reused.Source, runningIcon), "Fallback must not override a reused template's running-window icon");
    }

    private static void AnimationAndDetach()
    {
        var reveal = new PinnedIconReveal(true, true);
        var first = new Image { Source = Icon() };
        var second = new Image { Source = Icon() };
        reveal.Add(second, 1);
        reveal.Add(first, 0);
        reveal.Seal();
        Pump(90);
        Check(reveal.Finished && first.HasAnimatedProperties && second.HasAnimatedProperties, "On must attach reveal animations");
        Check(first.RenderTransform is TranslateTransform, "Reveal must use a transform, not change layout");
        reveal.Remove(first);
        Check(first.Opacity == 1 && !first.HasAnimatedProperties, "Unloading must cancel the image animation");
        Pump(1000);
        Check(second.Opacity == 1 && !second.HasAnimatedProperties, "The animation must finish and release its opacity clock");
        reveal.Dispose();
        using var pending = new PinnedIconReveal(false, false);
        var absent = new Image();
        pending.Add(absent, 0);
        pending.Dispose();
        Pump(120);
        Check(absent.Opacity == 1 && !pending.Finished, "Disposal must cancel pending publication and restore visibility");
    }

    private static void SharedResolution()
    {
        // At startup a worker thread and a bar can work out the same pin at once. Both must end up with one answer.
        var pin = new PinnedItem("shared.lnk", new ShellItem("shared.lnk"));
        var keys = new IReadOnlyList<string>[8];
        Parallel.For(0, keys.Length, i => keys[i] = pin.AppKeys);
        Check(keys.All(k => ReferenceEquals(k, keys[0])) && keys[0].SequenceEqual(["file:shared.lnk"]),
            "Every caller must get the same answer for a pin");
        Check(pin.TargetFile == "shared.lnk", "The target must come with the keys");
    }

    private static void EmptyAndLatePins()
    {
        using var empty = new PinnedIconReveal(true, false);
        empty.Seal();
        var later = new Image();
        empty.Add(later, 0);
        Pump(100);
        Check(empty.Finished && later.Opacity == 1, "An empty initial pass must not hide a pin added later");

        using var pending = new PinnedIconReveal(false, false);
        var initial = new Image();
        pending.Add(initial, 0);
        pending.Seal();
        pending.Add(later, 1);
        Check(later.Opacity == 1 && initial.Opacity == 0, "Later pins must not join an already sealed startup batch");
        pending.Remove(initial);
        Check(pending.Finished, "Removing the entire sealed batch must finish it");
    }
}

public sealed record IconData(ImageSource? Icon);
public sealed record PinData(ItemData Item);
public sealed record ItemData(ImageSource? LargeIcon);
public sealed class ButtonData(bool pinned, ImageSource? icon)
{
    public bool IsPinned => pinned;
    public IconData First { get; } = new(icon);
    public PinData Pin { get; } = new(new(icon));
}
