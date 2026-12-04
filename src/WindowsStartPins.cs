using System.Diagnostics;
using System.Text.Json;
using System.Windows.Threading;

namespace ClearStart;

/// <summary>
/// The apps pinned to Windows' own Start menu. File Explorer's "Pin to Start" pins there, and so does Windows' Start
/// menu itself, so this is where a program pinned outside ClearStart ends up: Windows makes a shortcut to it in the
/// Start menu's Programs folder and adds that to its list.
///
/// Windows keeps the list in a file of its own that only it can read, and hands it out through its
/// <c>Export-StartLayout</c> command: a line for each pin, in order, naming a shortcut, a Store app or a desktop app's
/// ID. That command is run in a hidden Windows PowerShell, which takes about a second, so never on the thread that
/// draws. It only answers in a signed-in desktop session with Explorer running.
/// </summary>
internal static class WindowsStartPins
{
    /// <summary>The longest the command gets before it is given up on.</summary>
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(30);

    /// <summary>The folder Windows' Start menu keeps its pins in.</summary>
    public static string StateFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        @"Packages\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\LocalState");

    /// <summary>The files in <see cref="StateFolder"/> that Windows rewrites when its pins change: start2.bin today.</summary>
    public const string StateFiles = "start*.bin";

    /// <summary>
    /// Windows' Start pins in its order, each as ClearStart pins it: a shortcut's path, or an app's name in the apps
    /// folder. Null when Windows could not be asked, or did not answer with a list. Takes about a second: not for the
    /// thread that draws.
    /// </summary>
    public static List<string>? Read()
    {
        string file = Path.Combine(Path.GetTempPath(), $"ClearStart-start-pins-{Guid.NewGuid():N}.json");
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            // The command's module has a script in it, which Windows' usual policy would not load.
            start.ArgumentList.Add("-ExecutionPolicy");
            start.ArgumentList.Add("Bypass");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add($"Export-StartLayout -LiteralPath '{file.Replace("'", "''")}'");

            using var process = Process.Start(start);
            if (process == null)
            {
                Log.Warn("Windows' Start pins could not be read: Windows PowerShell did not start");
                return null;
            }
            // Read as it comes, so a lot of it cannot hold the command up.
            var said = process.StandardError.ReadToEndAsync();
            _ = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit((int)ReadLimit.TotalMilliseconds))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* gone already */ }
                Log.Warn($"Windows' Start pins could not be read: no answer in {ReadLimit.TotalSeconds:0} s");
                return null;
            }
            if (process.ExitCode != 0 || !File.Exists(file))
            {
                string why = said.Wait(2000) ? FirstLine(said.Result) : "";
                Log.Warn($"Windows' Start pins could not be read (exit code {process.ExitCode}){(why.Length > 0 ? ": " + why : "")}");
                return null;
            }
            var pins = PathsOf(File.ReadAllText(file));
            if (pins == null) Log.Warn("Windows' Start pins could not be read: Windows did not answer with a list of pins");
            return pins;
        }
        catch (Exception ex)
        {
            Log.Warn("Windows' Start pins could not be read: " + ex.Message);
            return null;
        }
        finally
        {
            try { File.Delete(file); } catch { /* left in the temporary folder */ }
        }
    }

    private static string FirstLine(string text) =>
        text.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) ?? "";

    /// <summary>
    /// The pins in Windows' answer, in its order and each once: a shortcut by its path, a Store app or a desktop app
    /// with an ID by its name in the apps folder. What is neither, as a pinned web page is, is left out. Null when the
    /// answer is not a list of pins.
    /// </summary>
    internal static List<string>? PathsOf(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("pinnedList", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var pins = new List<string>();
            var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                // Windows names a shortcut from a folder it knows by a name: %APPDATA%\Microsoft\Windows\Start Menu\...
                string? pin = Text(entry, "desktopAppLink") is { } link ? Environment.ExpandEnvironmentVariables(link)
                    : Text(entry, "packagedAppId") is { } storeApp ? AppCatalog.AppsFolderPrefix + storeApp
                    : Text(entry, "desktopAppId") is { } desktopApp ? AppCatalog.AppsFolderPrefix + desktopApp
                    : null;
                if (pin != null && listed.Add(pin)) pins.Add(pin);
            }
            return pins;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text)
            ? text.Trim()
            : null;

    /// <summary>
    /// What a list just read means to a ClearStart that follows Windows' pins, given the list it saw last
    /// (<paramref name="seen"/>, null when it never saw one).
    /// <para><c>Fresh</c>: the pins that are new in Windows since then, to pin here. The first list ever seen has none:
    /// following starts from what is pinned then. <c>Seen</c>: the list to keep for the next time, or null to keep the
    /// one there is. A pin taken off in Windows leaves it, so pinning it there again brings it over again; a pin taken
    /// off here stays in it, so it does not come back by itself.</para>
    /// <para>An empty list is not believed, the first one neither: were it kept, every pin would count as new the
    /// next time and come over at once. So a Start menu with nothing pinned is followed from its first pin on, which
    /// does not come over itself.</para>
    /// </summary>
    internal static (List<string> Fresh, List<string>? Seen) Follow(IReadOnlyCollection<string>? seen, IReadOnlyList<string> now)
    {
        var none = new List<string>();
        if (now.Count == 0) return (none, null);
        if (seen == null) return (none, now.ToList());
        var before = new HashSet<string>(seen, StringComparer.OrdinalIgnoreCase);
        var fresh = now.Where(pin => !before.Contains(pin)).ToList();
        bool same = fresh.Count == 0 && before.Count == now.Count;
        return (fresh, same ? null : now.ToList());
    }
}

/// <summary>
/// Reads Windows' Start pins when they may have changed, and hands the list on. Windows rewrites a file of its own a
/// few seconds after a pin is added or taken off (start2.bin, five seconds after a "Pin to Start" on the PC it was
/// timed on), and at no other time that was seen. So that file is watched, and the pins are read once it has been left
/// alone for a moment.
///
/// A read that fails is tried again a few times: right after signing in Windows may not answer yet.
/// </summary>
internal sealed class WindowsStartPinWatch : IDisposable
{
    /// <summary>How long Windows' file is left alone before the pins are read.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    /// <summary>How long after a read that failed the next one is tried.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(20);

    /// <summary>How many times a read that failed is tried again.</summary>
    public const int Retries = 3;

    private readonly Func<List<string>?> _read;
    private readonly Action<IReadOnlyList<string>> _found;
    private readonly Dispatcher _dispatcher;
    private readonly TimeSpan _settle;
    private readonly TimeSpan _retryAfter;
    private readonly DispatcherTimer _timer;
    private FileSystemWatcher? _watcher;
    private bool _reading;
    private bool _changedWhileReading;
    private int _failed;
    private bool _disposed;

    /// <param name="read">Reads the pins, off the dispatcher's thread; null when they could not be read.</param>
    /// <param name="found">Called on the dispatcher's thread with each list read.</param>
    /// <param name="folder">The folder with Windows' file in it; Windows' own when left out.</param>
    /// <param name="settle">How long the file is left alone before the pins are read.</param>
    /// <param name="retryAfter">How long after a read that failed the next one is tried.</param>
    public WindowsStartPinWatch(Func<List<string>?> read, Action<IReadOnlyList<string>> found, Dispatcher dispatcher,
        string? folder = null, TimeSpan? settle = null, TimeSpan? retryAfter = null)
    {
        _read = read;
        _found = found;
        _dispatcher = dispatcher;
        _settle = settle ?? Settle;
        _retryAfter = retryAfter ?? RetryAfter;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        _timer.Tick += Timer_Tick;
        Watch(folder ?? WindowsStartPins.StateFolder);
    }

    /// <summary>Whether Windows' file is watched. Without it the pins are read only when <see cref="ReadNow"/> is called.</summary>
    public bool Watches => _watcher != null;

    private void Watch(string folder)
    {
        if (!Directory.Exists(folder))
        {
            Log.Warn("Windows' Start pins are not watched: Windows' Start menu has no folder of its own here");
            return;
        }
        try
        {
            var watcher = new FileSystemWatcher(folder, WindowsStartPins.StateFiles)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Created += File_Changed;
            watcher.Changed += File_Changed;
            watcher.Renamed += File_Changed;
            // Too many changes at once for Windows to list them: something changed all the same.
            watcher.Error += (_, _) => Changed();
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex)
        {
            Log.Warn("Windows' Start pins are not watched: " + ex.Message);
        }
    }

    private void File_Changed(object sender, FileSystemEventArgs e) => Changed();

    /// <summary>From any thread: the pins may have changed, so read them once the file has been left alone.</summary>
    private void Changed()
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_disposed) return;
            _failed = 0;
            if (_reading)
            {
                _changedWhileReading = true;
                return;
            }
            ReadIn(_settle);
        }));
    }

    /// <summary>Reads the pins now, on the dispatcher's thread's say: at startup, when nothing has changed yet.</summary>
    public void ReadNow()
    {
        if (_disposed) return;
        _failed = 0;
        if (_reading) _changedWhileReading = true;
        else ReadIn(TimeSpan.Zero);
    }

    private void ReadIn(TimeSpan wait)
    {
        _timer.Stop();
        _timer.Interval = wait;
        _timer.Start();
    }

    private async void Timer_Tick(object? sender, EventArgs e)
    {
        _timer.Stop();
        if (_disposed || _reading) return;
        _reading = true;
        List<string>? pins = null;
        try
        {
            pins = await Task.Run(_read);
        }
        catch (Exception ex)
        {
            Log.Warn("Windows' Start pins could not be read: " + ex.Message);
        }
        _reading = false;
        if (_disposed) return;

        if (_changedWhileReading)
        {
            // What was read may be from before that change: read again once the file is left alone.
            _changedWhileReading = false;
            ReadIn(_settle);
        }
        else if (pins == null && _failed < Retries)
        {
            _failed++;
            ReadIn(_retryAfter);
        }
        if (pins != null) Ui.Safe(() => _found(pins), "Following Windows' Start pins");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        if (_watcher == null) return;
        try
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not stop watching Windows' Start pins: " + ex.Message);
        }
        _watcher = null;
    }
}
