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
    private static void Main()
    {
        // These controls never acquire a window handle. No ClearStart host, Explorer hooks, settings files or screenshots.
        LazyPins();
        Together();
        EmptyAndLatePins();
        FallbackAndReuse();
        AnimationAndDetach();
        SharedResolution();
        WindowsOnTheirPins();
        Console.WriteLine("PASS: lazy pins, taskbar icon priority, grouped reveal, fallback/rebinding, animation and disposal, shared pin resolution, windows on their pins");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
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

    // Paths as Windows has them; nothing here touches the disk or the shell.
    private const string ProgramFilesX86 = "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}";
    private const string SteamExe = @"C:\Program Files (x86)\Steam\steam.exe";
    private const string SteamId = ProgramFilesX86 + @"\Steam\steam.exe";
    private const string XboxId = "Microsoft.GamingApp_8wekyb3d8bbwe!Microsoft.Xbox.App";
    private const string DiscordId = "com.squirrel.Discord.Discord";

    private static PinnedItem Pin(string path) => new(path, new ShellItem(path));

    /// <summary>Which of the pins a window with these keys goes on, as the taskbar works it out; null for none.</summary>
    private static PinnedItem? PinFor(List<string> windowKeys, params PinnedItem[] pins)
    {
        var claims = new AppClaims<PinnedItem>();
        foreach (var pin in pins) claims.Claim(pin.AppKeys, pin);
        return claims.OwnerOf(windowKeys);
    }

    private static void WindowsOnTheirPins()
    {
        // Steam: the pin starts steam.exe, but Steam's window is drawn by steamwebhelper.exe, a program of its own.
        // The program files differ; Windows' app ID for the window is the one it has for the pin.
        string steamLnk = @"C:\Users\me\Pinned\Steam.lnk";
        ShellLink.Targets[steamLnk] = SteamExe;
        AppResolver.Shortcuts[steamLnk] = SteamId;
        var steam = Pin(steamLnk);
        Check(steam.AppKeys.Contains("id:" + SteamId) && steam.AppKeys.Contains("file:" + SteamExe),
            "A shortcut pin must carry Windows' app ID for it as well as its program file");
        string helper = @"C:\Program Files (x86)\Steam\bin\cef\cef.win64\steamwebhelper.exe";
        Check(PinFor(AppKey.ForWindow(SteamId, helper, null), steam) == steam,
            "Steam's window must go on Steam's pin");
        Check(PinFor(AppKey.ForWindow(null, helper, null), steam) == null,
            "By its program file alone Steam's window does not match: the bug this fixes");

        // A game Steam started is an app of its own, though it lives in Steam's folder and Steam started it.
        string game = @"C:\Program Files (x86)\Steam\steamapps\common\Game\game.exe";
        Check(PinFor(AppKey.ForWindow(ProgramFilesX86 + @"\Steam\steamapps\common\Game\game.exe", game, null), steam) == null,
            "A game must not go on Steam's pin");

        // Xbox from the app list: the pin is the app's ID; its window is a packaged desktop program.
        var xbox = Pin("apps:" + XboxId);
        string xboxExe = @"C:\Program Files\WindowsApps\Microsoft.GamingApp_2512.1001.0.0_x64__8wekyb3d8bbwe\XboxPcApp.exe";
        Check(PinFor(AppKey.ForWindow(XboxId, xboxExe, XboxId), xbox, steam) == xbox, "Xbox's window must go on Xbox's pin");

        // Xbox pinned by a shortcut that names neither a file nor an app ID the shortcut can be asked for: only Windows
        // knows which app it starts.
        string xboxLnk = @"C:\Users\me\Pinned\Xbox.lnk";
        ShellLink.Targets[xboxLnk] = null;
        AppResolver.Shortcuts[xboxLnk] = XboxId;
        var xboxShortcut = Pin(xboxLnk);
        Check(xboxShortcut.AppKeys.SequenceEqual(["id:" + XboxId]), "A shortcut to a Store app must carry its app ID");
        Check(PinFor(AppKey.ForWindow(XboxId, xboxExe, XboxId), steam, xboxShortcut) == xboxShortcut,
            "Xbox's window must go on a shortcut pin of Xbox");

        // Discord's shortcut starts its updater with the app ID Discord gives its program, not its windows: only
        // Windows can say which app the window is.
        string discordLnk = @"C:\Users\me\Pinned\Discord.lnk";
        ShellLink.Targets[discordLnk] = @"C:\Users\me\AppData\Local\Discord\Update.exe";
        ShellLink.AppIds[discordLnk] = DiscordId;
        AppResolver.Shortcuts[discordLnk] = DiscordId;
        var discord = Pin(discordLnk);
        Check(discord.AppKeys.Count(key => key == "id:" + DiscordId) == 1, "A key the pin has twice must be kept once");
        string discordExe = @"C:\Users\me\AppData\Local\Discord\app-1.0.9200\Discord.exe";
        Check(PinFor(AppKey.ForWindow(DiscordId, discordExe, null), steam, discord) == discord,
            "A window whose program names its app ID must go on that app's pin");

        // A desktop program pinned from the app list is named there by the app ID Windows gives it.
        var steamFromList = Pin("apps:" + SteamId);
        Check(PinFor(AppKey.ForWindow(SteamId, helper, null), steamFromList) == steamFromList,
            "Steam pinned from the app list must take Steam's window");

        // A program file pinned straight: Windows' app ID for the program, beside the file.
        string notepad = @"C:\Program Files\Notepad++\notepad++.exe";
        AppResolver.Programs[notepad] = "{6D809377-6AF0-444B-8957-A3773F02200E}\\Notepad++\\notepad++.exe";
        var notepadPin = Pin(notepad);
        Check(notepadPin.AppKeys.SequenceEqual(["id:" + AppResolver.Programs[notepad], "file:" + notepad]),
            "A program pin must carry Windows' app ID for it and its file");

        // Without Windows' answer (the resolver could not be asked) windows still go on their pins by program file.
        Check(PinFor(AppKey.ForWindow(null, notepad, null), steam, notepadPin) == notepadPin,
            "A window must still go on its pin by its program file");

        // Where the two disagree, Windows' answer decides, as on its own taskbar.
        Check(PinFor(AppKey.ForWindow(DiscordId, SteamExe, null), steam, discord) == discord,
            "Windows' app ID must decide before the program file");

        // Termius, as seen on a real PC: its shortcut names one app ID and its window another, so neither Windows'
        // answer nor the shortcut's own ID matches, and the program file has to.
        string termiusLnk = @"C:\Users\me\Pinned\Termius.lnk";
        string termiusExe = @"C:\Users\me\AppData\Local\Programs\Termius\Termius.exe";
        ShellLink.Targets[termiusLnk] = termiusExe;
        ShellLink.AppIds[termiusLnk] = "com.termius.mac";
        AppResolver.Shortcuts[termiusLnk] = "com.termius.mac";
        var termius = Pin(termiusLnk);
        Check(PinFor(AppKey.ForWindow("electron.app.Termius", termiusExe, null), steam, termius) == termius,
            "A window must still go on its pin by program file when the app IDs disagree");

        // Windows with no pin, grouped all at once, so the order they come in changes nothing.
        string editor = @"C:\Apps\Editor\Editor.exe";
        string editorId = ProgramFilesX86 + @"\Apps\Editor\Editor.exe";
        var named = AppKey.ForWindow(editorId, editor, null);
        var unnamed = AppKey.ForWindow(null, editor, null);
        foreach (var order in new[] { new[] { named, unnamed }, new[] { unnamed, named } })
        {
            var groups = AppGroups.Assign(order);
            Check(groups[0] == groups[1], "A program's windows must share a button, also one Windows could not be asked about");
        }

        string chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        var browser = AppKey.ForWindow("Chrome", chrome, null);
        var webApp = AppKey.ForWindow("Chrome._crx_abcdefghijklmnop", chrome, null);
        var ownIdOnly = AppKey.ForWindow(null, chrome, "Chrome._crx_qrstuvwxyzabcdef");
        var plainChrome = AppKey.ForWindow(null, chrome, null);
        foreach (var order in new[]
        {
            new[] { browser, plainChrome, webApp, ownIdOnly },
            new[] { plainChrome, ownIdOnly, webApp, browser },
        })
        {
            var groups = AppGroups.Assign(order);
            string Of(List<string> keys) => groups[Array.IndexOf(order, keys)];
            Check(Of(browser) != Of(webApp), "A web app must not join its browser's button");
            Check(Of(ownIdOnly) != Of(browser) && Of(ownIdOnly) != Of(webApp),
                "A window must go by the app ID it names itself when Windows gives none");
            Check(Of(plainChrome) != Of(browser) && Of(plainChrome) != Of(webApp),
                "A window with no app ID must not be guessed onto one of two apps of its program");
        }

        // One app's windows drawn by two programs: the same app ID, wherever it stands among their keys.
        var mainWindow = AppKey.ForWindow("Example.App", @"C:\Apps\Example\Main.exe", null);
        var helperWindow = AppKey.ForWindow(null, @"C:\Apps\Example\Helper.exe", "example.app");
        var shared = AppGroups.Assign([helperWindow, mainWindow]);
        Check(shared[0] == shared[1], "Windows naming one app must share a button, whatever their programs");

        // The first pin to name a key keeps it.
        var secondSteam = Pin("apps:" + SteamId);
        Check(PinFor(AppKey.ForWindow(SteamId, helper, null), steam, secondSteam) == steam, "The first pin must keep a key");

        // Steam as it really is (read on a live PC): its windows name themselves Valve.Steam.Client, which no pin has,
        // and are drawn by steamwebhelper.exe, but they say steam.exe starts them again. Pinned from the app list, Steam
        // is named by the ID Windows gives steam.exe, and its program file is steam.exe.
        const string steamClientId = "Valve.Steam.Client";
        AppCatalog.Files["apps:" + SteamId] = SteamExe;
        var steamListed = Pin("apps:" + SteamId);
        Check(steamListed.AppKeys.SequenceEqual(["id:" + SteamId, "file:" + SteamExe]),
            "A desktop program pinned from the app list must carry its program file too");
        var steamWindow = AppKey.ForWindow(steamClientId, helper, steamClientId, AppKey.ForRelaunch(SteamExe));
        Check(steamWindow.SequenceEqual(["id:" + steamClientId, "file:" + helper, "file:" + SteamExe]),
            "The program a window says starts it must come last, once");
        Check(PinFor(steamWindow, steamListed) == steamListed, "Steam's window must go on Steam pinned from the app list");
        Check(PinFor(steamWindow, steam) == steam, "Steam's window must go on a Steam shortcut");
        Check(PinFor(AppKey.ForWindow(steamClientId, helper, steamClientId), steamListed) == null,
            "Without the program it says starts it, Steam's window matches no pin: what the live check found");
        // What a window is decides before what starts it: a window whose own program is pinned stays on that pin.
        Check(PinFor(AppKey.ForWindow(null, notepad, null, AppKey.ForRelaunch(SteamExe)), steamListed, notepadPin) == notepadPin,
            "A window must go on its own program's pin before the pin of what starts it");
        var helperPin = Pin(helper);
        Check(PinFor(steamWindow, steamListed, helperPin) == helperPin,
            "A pin of the window's own program must win over an earlier pin of what starts it");
        Check(AppGroups.Assign([steamWindow])[0] == "id:" + steamClientId,
            "With no pin, Steam's windows must still group by the app ID they name");

        // Reading the command a window says it is started with: quoted or not, with arguments or not.
        Check(AppKey.ForRelaunch(SteamExe) == "file:" + SteamExe, "An unquoted path with spaces must be read whole");
        Check(AppKey.ForRelaunch("\"C:\\Users\\me\\AppData\\Local\\Discord\\Update.exe\" --processStart Discord.exe")
              == @"file:C:\Users\me\AppData\Local\Discord\Update.exe", "A quoted path must be read without its arguments");
        Check(AppKey.ForRelaunch(@"C:\Program Files\App\app.exe --flag") == @"file:C:\Program Files\App\app.exe",
            "An unquoted path must be read without its arguments");
        Check(AppKey.ForRelaunch(@"C:\Tools\my.exes\run.exe -x") == @"file:C:\Tools\my.exes\run.exe",
            "A path must end at the .exe that ends a word");
        Check(AppKey.ForRelaunch(@"shell:AppsFolder\" + XboxId) == "id:" + XboxId, "An app-list command must name the app");
        Check(AppKey.ForRelaunch("notepad.exe") == null && AppKey.ForRelaunch(" ") == null &&
              AppKey.ForRelaunch(@"C:\Docs\notes.txt") == null, "A command with no full program path must name nothing");

        Check(AppKey.ForWindow(XboxId, xboxExe, XboxId).SequenceEqual(["id:" + XboxId, "file:" + xboxExe]),
            "A window's keys must come once each, Windows' answer first");
        Check(AppKey.ForWindow(" ", null, "").Count == 0, "A window with nothing to go by has no keys");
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
