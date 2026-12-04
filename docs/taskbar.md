# The taskbar

[← Back to the README](../README.md)

Each monitor has its own bar, and each bar is set up on its own.

<p align="center">
  <img src="images/bar-default.png" alt="The default taskbar: Start, search, app buttons, weather, tray icons, network and volume, and the clock">
</p>

From left to right: **Start**, the **search button**, the **app buttons**, the **weather**, the
**tray icons** with the arrow for the hidden ones, **network and volume**, and the **clock**. A
[Cast](#cast) button can join them. While a newer version of ClearStart is out, a download button
with a blue dot sits on the main bar next to the weather; see [Updates](updates.md).

A bar cannot be minimized. When another program minimizes every window on the desktop, the bars come
straight back, and [the log](getting-started.md#where-clearstart-keeps-things) gets a line for each. A
program that keeps doing it gets the bars back every time, and the log a few lines a minute.

- [The bar's right-click menu](#the-bars-right-click-menu)
- [Moving and resizing](#moving-and-resizing)
- [The Start button](#the-start-button)
- [The search button](#the-search-button)
- [App buttons](#app-buttons)
- [Pinned apps, bar by bar](#pinned-apps-bar-by-bar)
- [Monitors without a bar](#monitors-without-a-bar)
- [Pins from the Windows taskbar](#pins-from-the-windows-taskbar)
- [Tray icons](#tray-icons)
- [Cast](#cast)
- [The clock](#the-clock)
- [Network and volume](#network-and-volume)
- [Weather](#weather)

## The bar's right-click menu

Right-click an empty part of a bar:

| Entry | What it does |
| --- | --- |
| Show desktop | Minimizes everything; again brings the windows back. |
| Task Manager | Opens it. |
| Move this taskbar | Top, Bottom, Left side, Right side, or the same place as the Windows taskbar (the default). |
| Start button | With the app buttons, in the corner at the start of the bar, at the far end, or hidden. "Use this on every taskbar" copies the choice to all bars. "Change its design…" opens the settings at the Start button's designs. |
| Pinned apps on this taskbar | Which pinned apps this bar shows: all of them, only the ticked ones, or none. Below that are the pinned apps themselves; clicking one puts it on this bar or takes it off. |
| Hide / Show the search button | Takes the search button off every bar, or puts it back. |
| Hide this taskbar | Takes the bar off this monitor altogether. Greyed out on the last bar left. |
| Show the taskbar on | Appears once a bar is hidden: lists the monitors without one, to bring a bar back. |
| Lock / Unlock taskbar size | Stops, or allows, resizing by dragging. |
| Settings | Opens [the settings window](settings.md). |
| Exit ClearStart | Closes it. In live mode this brings the Windows taskbar back. |

## Moving and resizing

**Move a bar** from its right-click menu (**Move this taskbar**) or from the Taskbar page of the
settings. A bar can sit on any of the four edges. It moves in place: the bar stays open and only
its content is laid out again for the new edge.

<p align="center">
  <img src="images/desktop-side.png" alt="A taskbar on the left edge with the start menu open beside it">
</p>

**Resize a bar** by dragging the edge that faces the desktop. Top and bottom bars go from 28 to
120 thick, side bars from 56 to 240. The icons grow and shrink with the bar unless you set a fixed
size in the settings. While you drag, only the bar itself changes size. When you let go, Windows
makes room for it, moving maximized windows out of its way, and the new size is saved.

In live mode ClearStart works to keep the Windows taskbar hidden through all of this. Explorer puts its taskbar back
on screen whenever the docked bars change: a bar moving or resizing, a monitor coming or going,
Explorer itself restarting. ClearStart watches for that from a thread of its own and hides it
again when Windows reports it, independently of bar layout. That report comes after Windows has
shown the taskbar. So ClearStart also keeps the hidden taskbar see-through: shown again, it draws
nothing in the moment before it is hidden again. A taskbar window becomes see-through the first
time it is hidden, once its Explorer has run for 15 seconds. One that Explorer has only just made
(Explorer started again, or a monitor was added) can still be seen for a frame; zero flashes are
not guaranteed. Hides finish before shutdown restores the Windows taskbar, so a queued hide cannot
arrive after that restoration, and the taskbar is made solid again before it is shown.

A copy that was ended without the chance to clean up leaves the Windows taskbar hidden and
see-through. If Windows then shows it, it draws nothing, and clicks go through it to whatever is
behind.
[`--restore`](../README.md#getting-the-windows-taskbar-back) puts that right, and so does starting
ClearStart and closing it. Beside [early startup](early-startup.md)'s guard, which stops the
taskbar being shown at all, the taskbar stays solid.

| | |
| --- | --- |
| Thin (28) | <img src="images/bar-thin.png" alt="A thin taskbar"> |
| Default (44) | <img src="images/bar-default.png" alt="The default taskbar"> |
| Thick (72) | <img src="images/bar-thick.png" alt="A thick taskbar"> |

A bar on a small second monitor (under 900 long when flat, under 600 when on its side) leaves out
the tray icons, clock and weather to make room for app buttons.

## The Start button

It can sit in four places, chosen for each bar from its right-click menu or the settings:

| | |
| --- | --- |
| With the apps (the default) | <img src="images/bar-default.png" alt="Start next to the app buttons"> |
| In the corner | <img src="images/bar-start-corner.png" alt="Start in the corner at the start of the bar"> |
| At the far end | <img src="images/bar-start-end.png" alt="Start at the far end of the bar"> |
| Hidden | The bar has no Start button; the search button stays with the apps. |

What it looks like is chosen once for every bar. See
[the Start button's designs](settings.md#the-start-button).

## The search button

A magnifier next to Start, on every bar. It goes wherever Start goes (on Start's inner side when
Start is at the far end), and when Start is hidden it sits with the app buttons.

It can open one of two things:

| Choice | What a click opens |
| --- | --- |
| **Windows Search** (the default) | Windows' own search, the one Win+S opens. It finds apps, files, settings and the web. |
| **ClearStart's menu** | The start menu with the cursor in its search box, so what you type next is the search. Finds apps, Windows' settings, and your files and folders by name, and runs commands. This is also what Start opens. |

Choose under **Settings → Taskbar → Search button opens**, or right-click the button:

| Entry | What it does |
| --- | --- |
| Opens Windows Search | Makes a click open Windows Search. |
| Opens ClearStart's search | Makes a click open the start menu. |
| Hide the search button | Takes it off every bar. A bar's right-click menu or the Taskbar page brings it back. |
| Taskbar settings | Opens the settings at the Taskbar page. |

## App buttons

At startup the bar, Start button and clock do not wait for pinned icons. Each bar prepares its
initial pinned icons together. With **Settings → Taskbar → Animate pinned icons at startup** off
(the default), they appear together. With it on, they fade and slide into their reserved positions
in pinned order, in a sequence lasting under a second. Windows' animation preference takes priority.
The setting applies next launch; moving a bar or opening another app does not replay the animation.

An icon that has not arrived within two seconds of the controls loading gets a generic fallback,
so it cannot leave the group hidden indefinitely. A late icon replaces that fallback when Windows
provides it. This reveal affects pinned app images only, not the notification area or running-window
icons. The animation and grouped reveal have headless checks; their desktop appearance is not yet verified.

Each app has one button, with all of its windows behind it. A bar lists only the windows that are
on its own monitor. A mark under a button means the app is open, two marks mean it has more than
one window, and the app in front is highlighted.

| Action | Result |
| --- | --- |
| Rest the mouse on a running app | Small live previews of its windows open next to the button |
| Click, app not running | Opens it, on this bar's monitor |
| Click, one window | Brings it to the front, or minimizes it if it already was |
| Click, several windows | Opens the previews at once; click one to switch to it |
| On a preview: the × or a middle-click | Closes that window |
| Shift+click or middle-click | Opens a new window, on this bar's monitor |
| Ctrl+Shift+click | Opens a new window as administrator |
| Right-click | New window, pin or unpin, show or hide its pin on this taskbar, open file location, minimize / maximize / close |
| Mouse wheel over the buttons | Scrolls them when there are more than fit |

An app opened from a bar opens on that bar's monitor. ClearStart asks Windows to open it there, but
many apps put their window back where it was last. So for half a minute after the click, each new
window of that app that opens on another monitor is moved to the bar's monitor: the same size,
made smaller only to fit, at the same place on the screen as a share of it. A maximized window is
maximized there. A window that opens minimized or full screen stays where it opens, and so do the
windows of an app run as administrator, which Windows does not let ClearStart move. Opening the app
again from another bar in that half minute sends its next windows there instead. An app that keeps
to one window, open on another monitor, brings that window to the front instead of opening another:
when it does that within ten seconds of the click, that window is moved to the bar's monitor the
same way. From the start menu, though, the window that was in front before the menu opened stays
where it is. To have apps open where Windows puts them, switch off **Open apps on the monitor
they're clicked on** in [Settings → Taskbar](settings.md#taskbar).

A window that is minimized shrinks into its button on ClearStart's bar, and grows out of it when it
comes back: on the bar of its own monitor if that bar lists it, whichever edge the bar is on.
Windows asks where the button is before it draws that. Without an answer from ClearStart it used
the place of the hidden Windows taskbar, at the bottom of the screen. ClearStart answers in live
mode only; in preview mode the Windows taskbar is in view and its buttons are the ones to fly to.

With **Show window titles next to the icons** on, running apps show their title too:

<p align="center">
  <img src="images/bar-titles.png" alt="A taskbar with window titles next to the icons of the running apps">
</p>

Both **One button per app** and the titles are on the Taskbar page of the settings. With one
button per app switched off, every window gets a button of its own.

## Pinned apps, bar by bar

Drag a pinned app along the bar to move it. The other pinned apps slide aside to show where it
will land, and it settles there when you let go. The new order is the same on every bar.

The pinned apps can be on every bar or on the main bar only (**Settings → Taskbar → Pinned
apps**), and each bar can go its own way: all of them, none, or a chosen few.

Choose them in any of three places:

- the bar's right-click menu, under **Pinned apps on this taskbar**;
- a pinned app's right-click menu, with **Hide its pin from this taskbar**;
- the chips for each monitor on the Taskbar page of the settings.

Good to know:

- A bar that shows no pin for an app still shows that app's button while it has a window on that
  bar's monitor. Right-click it for **Show its pin on this taskbar**.
- An app pinned from a bar is put on that bar.
- Switching between every bar and the main bar resets the bars that were set to all or none, and
  leaves alone a bar with a chosen few.
- Until you pin, unpin or move something in ClearStart, it follows what is pinned in Windows.

## Monitors without a bar

A monitor whose bar is hidden has no bar at all, and its windows are listed on the main bar
instead.

The main bar is the main display's. If that one is hidden, it is the first monitor that still has
a bar, which then also carries the tray icons, clock and weather when those are not on every bar.
One monitor always keeps its bar, so there is a way back to the settings.

## Pins from the Windows taskbar

ClearStart starts with the apps pinned to the Windows taskbar, in the same order, apps from the
Microsoft Store among them. It keeps following them until you change the pins in ClearStart. From
then on the list is ClearStart's own.

A desktop app from the Microsoft Store has its windows under its pin, as on the Windows taskbar:
a window that does not say which app it is counts as the Store app its program belongs to.

To bring over apps pinned in Windows after that, click **Bring them over** beside **Apps pinned in
Windows** on the Taskbar page of the settings. It pins each one that is not pinned in ClearStart
yet, after the others. An app that is already there under the same name is left out, so nothing
comes over twice.

## Tray icons

Only the tray icons you choose sit on the bar. The rest wait behind the arrow beside them, as in
Windows. At first only the battery icon (on a laptop) is on the bar.

Windows' own network and volume icons are left out, because ClearStart's
[network and volume button](#network-and-volume) next to the clock does their job. Switch that
button off in the settings and they come back, behind the arrow.

<p align="center">
  <img src="images/tray-overflow.png" alt="The hidden tray icons, in the panel the arrow opens">
</p>

| Action | Result |
| --- | --- |
| Click the arrow | Opens the hidden icons. Click anywhere else, or press Esc, to close them |
| Drag an icon from the panel onto the bar | Keeps it on the bar, where you drop it. A line shows the spot |
| Drag an icon along the bar | Moves it |
| Drag an icon from the bar onto the arrow or into the panel | Hides it behind the arrow again |
| Click, double-click or right-click an icon | Goes to its app, on the bar or in the panel. The battery is the exception: see below |

Hold an icon on the arrow for a moment and the panel opens, so you can drop it in. Every bar shows
the same icons, and the choice is kept in the settings file as
[`taskbar.pinnedTrayIcons`](settings-file.md#taskbar). Tray icons need live mode: a preview has
none.

### The battery

Windows still puts its battery icon in the tray, but on Windows 11 it no longer answers it when
another taskbar is in charge: no tip, and a click only shows the busy pointer. ClearStart answers
it itself.

| Action | Result |
| --- | --- |
| Point at it | A tip with the charge, whether the PC is plugged in and charging, and about how long until it is full or how long the charge lasts |
| Click it | A panel with the same, each battery on its own when the laptop has two (its charge, and whether it is charging, in use or waiting), and a link to **Power & battery** settings. Click the icon again, or anywhere else, to close it |
| Right-click it | **Open Power & battery settings**, and **Power Options** and **Windows Mobility Center** where Windows still has them |

## Cast

A screen with waves. A click opens Windows' Cast panel, the one Windows+K opens: pick a wireless
display or a TV to show the screen on, or disconnect from one.

It is off at first. Switch it on under **Settings → Taskbar → Cast button**, and it sits between
the tray icons and the network glyph. **Show the Cast button on**, the line below it, puts it on
every bar or on the main one only. Until you choose, it is on every bar that has the clock.

## The clock

The clock shows the time and the date. When there is room it adds **the day of the week** between
them:

- on a top or bottom bar, once the bar is thick enough for three lines (about 56 and up);
- on a side bar, once it is wide enough for the longest day's name, so the clock keeps one shape
  all week.

<p align="center">
  <img src="images/bar-thick.png" alt="A thick taskbar whose clock shows the time, the day of the week and the date">
</p>

A very thin bar shows the time alone. Seconds can be switched on in the settings, and the clock
can be on every bar or on the main one only.

Clicking the clock opens Windows' notifications and calendar, in the corner of the screen of the
bar that was clicked. On a screen shorter than the main one, Windows' panel keeps its height and is
lined up with the bottom, where the calendar is; with many notifications, the top of the list is
above the screen.

## Network and volume

The network glyph follows the connection:

| Glyph | Meaning |
| --- | --- |
| A wired plug | On a cable |
| The Wi-Fi fan, with its signal strength | On Wi-Fi |
| A globe with a cross | No network |
| A warning version of the wired or Wi-Fi glyph | Connected, but no internet |

Clicking either glyph opens Windows' quick settings, on the screen of the bar that was clicked,
made to fit that screen if it is shorter than the main one. Right-clicking gives a menu for the one
under the mouse.

**Volume**

| Entry | What it does |
| --- | --- |
| Open Sound settings | The Windows page |
| Open Volume mixer | The classic mixer with a slider per app |
| Output device | Every output that is plugged in; pick one to play through it |
| Spatial sound | Off or Windows Sonic for Headphones. Other formats (Dolby, DTS) need their own app, so they are listed only while in use; "More spatial sound options" opens the Windows page |
| Sounds | The classic sound schemes window |
| Troubleshoot sound problems | Windows' sound troubleshooter |

If Windows refuses a switch made from this menu, its own settings page opens instead.

**Network:** Open Network & Internet settings, and Network connections.

## Weather

The weather sits before the tray icons: a picture, the temperature and, where there is room, the
conditions in words. Until a location is chosen it reads **Set location**; click it to choose one.

<p align="center">
  <img src="images/weather.png" alt="The weather panel: the weather now and the next five days">
</p>

| Action | Result |
| --- | --- |
| Click | Opens a panel with the weather now (feels like, humidity, wind) and the next five days |
| Right-click | Refresh now, set location, units, show conditions in words, show on every taskbar, hide |

The forecast comes from [Open-Meteo](https://open-meteo.com/), which needs no account. The place
name you type is sent to it once to look the place up. After that only the place's coordinates,
rounded to two decimals (about half a mile), and the units are sent, every 15 minutes by default.
Nothing is sent until a location is chosen, and Windows' location service is not used.
