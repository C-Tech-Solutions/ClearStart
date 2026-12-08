using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClearStart;

internal static partial class SelfTest
{
    /// <summary>
    /// What keeps the bars answering. A large picture comes back small and still the right way round, and one whose
    /// read breaks off is no picture at all; a settings page made when it is turned to looks the same as one the
    /// window opened on; and a wait on this thread is written down with what was clicked before it, as is a click
    /// taken late. A part that is merely new is marked as reported to screen readers, and a later change to it is left
    /// for WPF to report. The app list is read without this thread standing still for it. The pictures are the
    /// self-test's own, in its folder, and the wait is one it makes itself.
    /// </summary>
    private static async Task<object> CheckSpeedAsync(ShellHost host, string directory, List<string> errors)
    {
        var found = new Dictionary<string, object?>();

        // ---- Pictures: red on the left half and blue on the right, saved large and read back.
        BitmapSource Made(int width, int height)
        {
            int stride = width * 3;
            var pixels = new byte[stride * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    // Blue, green, red.
                    pixels[(y * stride) + (x * 3) + (x < width / 2 ? 2 : 0)] = 255;
                }
            }
            return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, stride);
        }

        string Saved(string name, BitmapEncoder encoder, params BitmapSource[] pictures)
        {
            string file = Path.Combine(directory, name);
            foreach (var picture in pictures) encoder.Frames.Add(BitmapFrame.Create(picture));
            using var stream = File.Create(file);
            encoder.Save(stream);
            return file;
        }

        var sizes = new Dictionary<string, string>();
        void Read(string what, string file, int width, int height)
        {
            if (StartGlyph.Picture(file) is not BitmapSource picture)
            {
                errors.Add($"Speed ({what}): the picture could not be read");
                return;
            }
            sizes[what] = $"{picture.PixelWidth}x{picture.PixelHeight}";
            // A pixel either way: the side that follows from the other is rounded.
            if (Math.Abs(picture.PixelWidth - width) > 1 || Math.Abs(picture.PixelHeight - height) > 1)
            {
                errors.Add($"Speed ({what}): read at {picture.PixelWidth}x{picture.PixelHeight}, not {width}x{height}");
                return;
            }
            var plain = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
            var pixel = new byte[4];
            bool Is(double across, bool red)
            {
                plain.CopyPixels(new Int32Rect((int)(picture.PixelWidth * across), picture.PixelHeight / 2, 1, 1), pixel, 4, 0);
                return red ? pixel[2] > 200 && pixel[0] < 60 : pixel[0] > 200 && pixel[2] < 60;
            }
            if (!Is(0.25, red: true) || !Is(0.75, red: false))
                errors.Add($"Speed ({what}): the picture read small is not red on the left and blue on the right");
        }

        Read("a large wide photo", Saved("speed-wide.jpg", new JpegBitmapEncoder { QualityLevel = 90 }, Made(2400, 1600)), 512, 341);
        Read("a large tall picture", Saved("speed-tall.png", new PngBitmapEncoder(), Made(900, 1800)), 256, 512);
        Read("a small picture", Saved("speed-small.png", new PngBitmapEncoder(), Made(300, 200)), 300, 200);
        Read("a picture of just the most", Saved("speed-most.png", new PngBitmapEncoder(), Made(512, 128)), 512, 128);
        // A file with the picture in two sizes, the small one first: the large one is taken, and made smaller.
        Read("a file of two sizes", Saved("speed-two.tif", new TiffBitmapEncoder(), Made(100, 50), Made(1000, 500)), 512, 256);
        found["pictureSizes"] = sizes;

        // ---- A large picture whose size reads but whose pixels do not is no picture. Left to itself WPF hands back
        // one clear pixel for it, and the Start button would be blank instead of showing its own sign.
        string breaking = Saved("speed-breaks-off.bmp", new BmpBitmapEncoder(), Made(1200, 800));
        using (var broken = new BreaksOff(File.OpenRead(breaking)))
        {
            // The size has to read through it, or the read below would fail for that and show nothing.
            int width = 0;
            string? why = null;
            try
            {
                width = BitmapDecoder.Create(broken, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelWidth;
            }
            catch (Exception ex)
            {
                why = ex.Message;
            }
            if (width != 1200)
            {
                errors.Add($"Speed: the size of the picture that breaks off was not read ({why ?? width.ToString()}), so nothing is checked with it");
            }
            else
            {
                broken.Position = 0;
                try
                {
                    var got = StartGlyph.Read(broken);
                    found["pictureThatBreaksOff"] = $"{got.PixelWidth}x{got.PixelHeight}";
                    errors.Add($"Speed: a picture whose read breaks off came back as {got.PixelWidth}x{got.PixelHeight}, not as no picture");
                }
                catch (Exception ex)
                {
                    found["pictureThatBreaksOff"] = ex.GetType().Name;
                }
            }
        }

        // ---- The settings window's pages, made when they are turned to.
        var view = new SettingsView(host, SettingsPage.Weather);
        int first = view.PagesMade;
        view.Show(SettingsPage.Taskbar);
        view.Show(SettingsPage.Weather);
        view.Show(SettingsPage.Taskbar);
        int turned = view.PagesMade;
        foreach (var page in Enum.GetValues<SettingsPage>()) view.Show(page);
        found["pagesMade"] = new[] { first, turned, view.PagesMade };
        if (first != 1 || turned != 2 || view.PagesMade != Enum.GetValues<SettingsPage>().Length)
            errors.Add($"Speed: {first} settings page(s) made at first, {turned} after turning to one more, {view.PagesMade} after all");

        // A page made late shows what the settings say, as one the window opened on does: the two are drawn and compared.
        foreach (var page in new[] { SettingsPage.Taskbar, SettingsPage.StartMenu })
        {
            string name = page.ToString().ToLowerInvariant();
            string direct = Path.Combine(directory, $"speed-settings-{name}-opened-on.png");
            string late = Path.Combine(directory, $"speed-settings-{name}-turned-to.png");
            await DrawAsync(new SettingsView(host, page) { Width = 880, Height = 1400 }, 880, 1400, direct);
            var other = new SettingsView(host, SettingsPage.Appearance) { Width = 880, Height = 1400 };
            other.Show(page);
            await DrawAsync(other, 880, 1400, late);
            int differ = PixelsThatDiffer(direct, late);
            found[$"{name}PixelsThatDiffer"] = differ;
            if (differ != 0) errors.Add($"Speed: the {page} settings page turned to differs from the one opened on in {differ} pixel(s)");
        }

        // ---- Parts that are merely new, marked as reported to screen readers ahead of WPF's own look.
        if (!PeerPrimer.CanWork)
        {
            errors.Add("Speed: this WPF no longer keeps what it last reported for a part where PeerPrimer looks for it");
        }
        else
        {
            var words = new Button { Content = "First words" };
            var grey = new CheckBox { Content = "Greyed", IsEnabled = false };
            var stack = new StackPanel { Children = { words, grey } };
            var box = new GroupBox { Header = "Box", Content = stack };
            void Lay()
            {
                box.Measure(new Size(400, 300));
                box.Arrange(new Rect(0, 0, 400, 300));
                box.UpdateLayout();
            }
            Lay();
            // A window seen for the first time: every part gets its peer, and its name and state are noted.
            var top = UIElementAutomationPeer.CreatePeerForElement(box);
            PeerPrimer.List(top, 0);
            var wordsPeer = UIElementAutomationPeer.FromElement(words);
            var greyPeer = UIElementAutomationPeer.FromElement(grey);
            if (wordsPeer == null || greyPeer == null)
            {
                errors.Add("Speed: listing a new window's parts did not give each of them a peer");
            }
            else
            {
                if (PeerPrimer.Recorded(wordsPeer) != ("First words", true) || PeerPrimer.Recorded(greyPeer) != ("Greyed", false))
                    errors.Add($"Speed: a new part was noted as {PeerPrimer.Recorded(wordsPeer)} and {PeerPrimer.Recorded(greyPeer)}");

                // A later change is not noted here: WPF finds it against what was noted, and reports it.
                words.Content = "Other words";
                grey.IsEnabled = true;
                Lay();
                if (PeerPrimer.Recorded(wordsPeer).Name != "First words" || wordsPeer.GetName() != "Other words"
                    || PeerPrimer.Recorded(greyPeer).Enabled || !greyPeer.IsEnabled())
                    errors.Add("Speed: a later change to a part was hidden from WPF's report of it");

                // A part added later gets its peer and its values; the list it will be added to is left for WPF,
                // which reports the part as added when it finds the list changed.
                int listed = top.GetChildren()?.Count ?? 0;
                var late = new Button { Content = "Late" };
                stack.Children.Add(late);
                Lay();
                using (var primer = new PeerPrimer(_ => { }))
                {
                    primer.Prime(box);
                }
                var latePeer = UIElementAutomationPeer.FromElement(late);
                int after = top.GetChildren()?.Count ?? 0;
                found["newParts"] = new { listed, after, late = latePeer == null ? "no peer" : PeerPrimer.Recorded(latePeer).ToString() };
                if (latePeer == null || PeerPrimer.Recorded(latePeer) != ("Late", true))
                    errors.Add("Speed: a part added later was not given a peer with its name and state noted");
                if (listed == 0 || after != listed)
                    errors.Add($"Speed: the list a part was added to went from {listed} to {after} before WPF could report it");
            }
        }

        // ---- The app list, read without this thread standing still for it.
        {
            var waits = new List<string>();
            var free = new UiWatch(Dispatcher.CurrentDispatcher, TimeSpan.FromMilliseconds(300), line =>
            {
                lock (waits) waits.Add(line);
            });
            var again = new AppCatalog();
            try
            {
                again.Load(watch: false);
                // Windows has handed the whole list over once no app has come for a second.
                var all = Stopwatch.StartNew();
                var quiet = Stopwatch.StartNew();
                int count = 0;
                while (all.Elapsed < TimeSpan.FromSeconds(30) && (count == 0 || quiet.Elapsed < TimeSpan.FromSeconds(1)))
                {
                    await Task.Delay(50);
                    if (again.Apps.Count == count) continue;
                    count = again.Apps.Count;
                    quiet.Restart();
                }
                await Task.Delay(400);
                string[] written;
                lock (waits) written = waits.ToArray();
                found["appListRead"] = new { apps = count, waits = written };
                if (count == 0) errors.Add("Speed: the app list read a second time gave no apps");
                if (written.Length > 0)
                    errors.Add("Speed: this thread stood still while the app list was read: " + string.Join(" | ", written));
            }
            finally
            {
                free.Dispose();
                again.Dispose();
            }
        }

        // ---- A wait on this thread, written down with what was clicked before it, and a click that was taken late.
        var lines = new List<string>();
        var watch = new UiWatch(Dispatcher.CurrentDispatcher, TimeSpan.FromMilliseconds(300), line =>
        {
            lock (lines) lines.Add(line);
        });
        try
        {
            var button = Inside<RadioButton>(view).First();
            watch.Saw("Left button down", button);
            // The wait: nothing on this thread answers for most of a second.
            Thread.Sleep(900);
            await Task.Delay(400);
            string[] written;
            lock (lines) written = lines.ToArray();
            found["waitsWritten"] = written;
            var match = written.Select(line => Regex.Match(line,
                @"^The bars did not answer for (\d+) ms; Left button down on RadioButton in SettingsView, \d+\.\d s before")).FirstOrDefault(m => m.Success);
            if (match == null || int.Parse(match.Groups[1].Value) is < 300 or > 5000)
                errors.Add("Speed: a wait of most of a second was not written down with what was clicked: " + string.Join(" | ", written));

            // A click taken late is written down too; not one taken in good time, or one whose time cannot be right.
            watch.Late("Left button up", button, 450);
            watch.Late("Left button up", button, 120);
            watch.Late("Left button up", button, int.MaxValue);
            watch.Late("Left button up", button, -5);
            lock (lines) written = lines.ToArray();
            found["waitsWritten"] = written;
            if (written.Count(line => line.StartsWith("The bars were ", StringComparison.Ordinal)) != 1
                || !written.Contains("The bars were 450 ms late for: Left button up on RadioButton in SettingsView"))
                errors.Add("Speed: a click taken late was not written down once: " + string.Join(" | ", written));
            if (watch.Reports != written.Length) errors.Add($"Speed: {watch.Reports} wait(s) counted, {written.Length} written down");
        }
        finally
        {
            watch.Dispose();
        }
        // Stopped: another wait is nobody's business.
        await Task.Delay(400);
        int before;
        lock (lines) before = lines.Count;
        watch.Late("Left button up", null, 450);
        Thread.Sleep(700);
        await Task.Delay(400);
        lock (lines)
        {
            if (lines.Count != before) errors.Add("Speed: a wait was written down after the watch was stopped");
        }

        return found;
    }

    /// <summary>A file that reads as far as its middle and no further, as one on a drive that went away would.</summary>
    private sealed class BreaksOff(Stream whole) : Stream
    {
        private readonly long _middle = whole.Length / 2;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => whole.Length;
        public override long Position { get => whole.Position; set => whole.Position = value; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long left = _middle - whole.Position;
            if (left <= 0) throw new IOException("The self-test's picture breaks off here.");
            return whole.Read(buffer, offset, (int)Math.Min(count, left));
        }

        public override long Seek(long offset, SeekOrigin origin) => whole.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) whole.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>How many pixels two picture files of one size differ in; every one of them if the sizes differ.</summary>
    private static int PixelsThatDiffer(string one, string other)
    {
        static (byte[] Pixels, int Width, int Height) Load(string file)
        {
            using var stream = File.OpenRead(file);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            var plain = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[plain.PixelWidth * plain.PixelHeight * 4];
            plain.CopyPixels(pixels, plain.PixelWidth * 4, 0);
            return (pixels, plain.PixelWidth, plain.PixelHeight);
        }

        var (a, width, height) = Load(one);
        var (b, otherWidth, otherHeight) = Load(other);
        if (width != otherWidth || height != otherHeight) return Math.Max(width * height, otherWidth * otherHeight);
        int differ = 0;
        for (int i = 0; i < a.Length; i += 4)
        {
            if (a[i] != b[i] || a[i + 1] != b[i + 1] || a[i + 2] != b[i + 2] || a[i + 3] != b[i + 3]) differ++;
        }
        return differ;
    }
}
