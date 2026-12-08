namespace ClearStart;

/// <summary>The right-click menus of the network and volume glyphs next to the clock, and of Windows' battery icon.</summary>
internal static class TrayMenus
{
    // The page with the output in use: its volume, format and spatial sound.
    private const string OutputSettings = "ms-settings:sound-defaultoutputproperties";

    public static List<MenuEntry> Sound()
    {
        var outputs = Audio.Outputs()
            .Select(o => new MenuEntry(o.Name, () => SwitchOutput(o), Checked: o.IsDefault))
            .ToList();

        var spatial = Audio.Spatial();
        var formats = new List<MenuEntry>();
        if (spatial is { Supported: true })
        {
            formats.AddRange(spatial.Formats.Select(f => new MenuEntry(f.Name, () => SwitchSpatial(f), Checked: f.IsActive)));
            formats.Add(new MenuEntry(null, null));
        }
        formats.Add(new MenuEntry("More spatial sound options…", () => Launcher.Start(OutputSettings)));

        return new List<MenuEntry>
        {
            new("Open Sound settings", () => Launcher.Start("ms-settings:sound")),
            new("Open Volume mixer", OpenVolumeMixer),
            new("Output device", null, Children: outputs),
            new(spatial == null ? "Spatial sound" : $"Spatial sound ({spatial.ActiveName})", null, Children: formats),
            new("Sounds", () => Launcher.Start("rundll32.exe", "shell32.dll,Control_RunDLL mmsys.cpl,,2")),
            new("Troubleshoot sound problems", Troubleshoot),
        };
    }

    public static List<MenuEntry> Network() => new()
    {
        new("Open Network & Internet settings", () => Launcher.Start("ms-settings:network")),
        new("Network connections", () => Launcher.Start("ncpa.cpl")),
    };

    public static List<MenuEntry> Battery()
    {
        var entries = new List<MenuEntry> { new("Open Power & battery settings", () => Launcher.Start("ms-settings:powersleep")) };
        // The Control Panel pages, where this Windows still has them.
        if (InSystemFolder("powercfg.cpl") is { } options) entries.Add(new("Power Options", () => Launcher.Start(options)));
        if (InSystemFolder("mblctr.exe") is { } mobility) entries.Add(new("Windows Mobility Center", () => Launcher.Start(mobility)));
        return entries;
    }

    private static void SwitchOutput(AudioOutput output)
    {
        if (output.IsDefault) return;
        if (Audio.SetDefaultOutput(output.Id))
        {
            Log.Info("Sound output switched to: " + output.Name);
        }
        else
        {
            // Windows said no; its own page can still do it.
            Launcher.Start("ms-settings:sound");
        }
    }

    private static async void SwitchSpatial(SpatialFormat format)
    {
        if (format.IsActive) return;
        try
        {
            if (await Audio.SetSpatialAsync(format.Id))
            {
                Log.Info("Spatial sound set to: " + format.Name);
            }
            else
            {
                // Windows keeps this switch to itself for some formats; its own page has it.
                Launcher.Start(OutputSettings);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not change spatial sound", ex);
        }
    }

    /// <summary>The classic mixer with one slider per app; the Settings page if Windows no longer has it.</summary>
    private static void OpenVolumeMixer()
    {
        if (InSystemFolder("SndVol.exe") is { } mixer) Launcher.Start(mixer);
        else Launcher.Start("ms-settings:apps-volume");
    }

    /// <summary>
    /// Windows moved its troubleshooters into the Get Help app; the old command still starts the sound one
    /// (or hands over to Get Help) where it exists.
    /// </summary>
    private static void Troubleshoot()
    {
        if (InSystemFolder("msdt.exe") is { } tool) Launcher.Start(tool, "/id AudioPlaybackDiagnostic");
        else Launcher.Start("ms-settings:troubleshoot");
    }

    private static string? InSystemFolder(string program)
    {
        string path = Path.Combine(Environment.SystemDirectory, program);
        return File.Exists(path) ? path : null;
    }
}
