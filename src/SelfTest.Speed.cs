using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClearStart;

internal static partial class SelfTest
{
    /// <summary>
    /// What keeps the bars answering. A large picture comes back small and still the right way round; a settings page
    /// made when it is turned to looks the same as one the window opened on; the settings window is got ready ahead of
    /// time a step at a time; and a wait on this thread is written down with what was clicked before it. The pictures
    /// are the self-test's own, in its folder, and the wait is one it makes itself.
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

        // ---- Something opened without waiting for Windows: asked for on a thread of its own, a single-threaded one,
        // while this one goes on. Nothing is opened here; the asking is a wait the test ends itself.
        using (var answered = new ManualResetEventSlim())
        {
            var apartment = ApartmentState.Unknown;
            int asker = 0;
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            var opening = Launcher.OnOwnThread(() =>
            {
                apartment = Thread.CurrentThread.GetApartmentState();
                asker = Environment.CurrentManagedThreadId;
                answered.Wait(TimeSpan.FromSeconds(5));
            });
            double held = System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds;
            bool stillAsking = opening.IsAlive;
            answered.Set();
            bool ended = opening.Join(TimeSpan.FromSeconds(5));
            found["openingHeldMs"] = Math.Round(held);
            if (!stillAsking || held > 1000) errors.Add($"Speed: opening something held its caller up ({held:0} ms)");
            if (!ended || apartment != ApartmentState.STA || asker == Environment.CurrentManagedThreadId)
                errors.Add($"Speed: something was opened on its caller's thread, or on one that is not single-threaded ({apartment})");
        }

        // ---- A wait on this thread, written down with what was clicked before it.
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
        Thread.Sleep(700);
        await Task.Delay(400);
        lock (lines)
        {
            if (lines.Count != before) errors.Add("Speed: a wait was written down after the watch was stopped");
        }

        return found;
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
