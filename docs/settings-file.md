# The settings file

[← Back to the README](../README.md)

```
%APPDATA%\ClearStart\settings.json
```

The file is created on the first run. Everything in the settings window and the right-click menus
is saved here, so you rarely need to open it. Saving the file by hand applies it: the bars close
and reopen, which takes a few seconds.

- [Taskbar](#taskbar)
- [Start menu](#start-menu)
- [Weather](#weather)
- [Updates](#updates)
- [Per-monitor settings](#per-monitor-settings)
- [Places](#places)

Keys are written here with a dot: `taskbar.edge` is the `edge` key inside the `taskbar` object.

## Taskbar

**Position and size**

| Key | Default | Meaning |
| --- | --- | --- |
| `taskbar.edge` | `auto` | Where bars sit: `auto` (where the Windows taskbar is), `bottom`, `top`, `left` or `right` |
| `taskbar.height` | `44` | Thickness of a top or bottom bar |
| `taskbar.width` | `72` | Thickness of a left or right bar |
| `taskbar.locked` | `false` | Bars cannot be resized by dragging |
| `taskbar.allMonitors` | `true` | A bar on every monitor, or only the main one |
| `taskbar.monitors` | none | Per-monitor differences, see [below](#per-monitor-settings) |

**Look**

| Key | Default | Meaning |
| --- | --- | --- |
| `taskbar.appearance` | `clear` | `clear`, `blur`, `acrylic` (frosted) or `opaque` (the color, solid, whatever its first pair says) |
| `taskbar.tint` | `#00000000` | Color drawn over the bar, as `#AARRGGBB`. The first pair is how solid it is: `00` fully see-through, `FF` solid. This is what the transparency slider changes |
| `taskbar.foreground` | `#FFFFFFFF` | Color of the clock and glyphs |

**Start button**

| Key | Default | Meaning |
| --- | --- | --- |
| `taskbar.startButton` | `withApps` | Where it sits: `withApps`, `corner`, `end` or `hidden` |
| `taskbar.startButtonStyle` | `squares` | Its design: `squares`, `dots`, `nineDots`, `diamond`, `ring`, `disc`, `hexagon`, `lines`, `home`, `star`, `sparkle`, `bolt`, `heart`, `text` or `picture` |
| `taskbar.startButtonScale` | `100` | Its size as a percentage of the usual one, 60 to 160 |
| `taskbar.startButtonColor` | empty | Its color, as `#RRGGBB`. Empty follows `taskbar.foreground`. A picture keeps its own colors |
| `taskbar.startButtonBackground` | `none` | A filled shape behind it: `none`, `circle` or `rounded`. Not behind a picture |
| `taskbar.startButtonBackgroundColor` | empty | That shape's color, as `#RRGGBB`. Empty is the Windows accent color |
| `taskbar.startButtonText` | `Start` | The word the `text` design shows, up to 16 characters |
| `taskbar.startButtonPicture` | empty | The file the `picture` design shows. If it cannot be shown, the bars show `squares` |
| `taskbar.startButtonPictureShape` | left out | How the picture is cut: `whole`, `square`, `rounded` or `circle`. Left out, it takes the shape `startButtonBackground` names |
| `taskbar.startButtonPictureZoom` | `100` | How far a cut picture is zoomed in, 100 to 400 percent |
| `taskbar.startButtonPictureX`, `taskbar.startButtonPictureY` | `0.5` | The middle of the part of a cut picture that shows, across and down it, from 0 to 1 |

**Search button**

| Key | Default | Meaning |
| --- | --- | --- |
| `taskbar.showSearchButton` | `true` | The search button next to Start, on every bar |
| `taskbar.searchButtonOpens` | `windows` | What a click on it opens: `windows` (Windows Search) or `menu` (ClearStart's start menu, ready for a search) |

**App buttons and pinned apps**

| Key | Default | Meaning |
| --- | --- | --- |
| `taskbar.alignment` | `center` | `center` or `left` |
| `taskbar.combineWindows` | `true` | One button per app. `false` gives every window its own button |
| `taskbar.showLabels` | `false` | Window titles next to the icons |
| `taskbar.tasksOnOwnMonitorOnly` | `true` | Each bar shows only the windows on its own monitor |
| `taskbar.openOnClickedMonitor` | `true` | An app opened from a bar or the start menu opens on that monitor. `false` leaves it where Windows puts it |
| `taskbar.iconSize` | `0` | App icon size on every bar, 16 to 48. `0` is automatic. A size too big for a bar is shrunk to fit |
| `taskbar.pinned` | `null` | Pinned launchers, in their order on the bar. `null` follows what is pinned in Windows |
| `taskbar.pinsOnAllMonitors` | `true` | The pinned apps on every bar, or only the main one. A monitor's own `pins` wins over this |

**Tray and clock**

| Key | Default | Meaning |
| --- | --- | --- |
| `taskbar.pinnedTrayIcons` | the battery | The tray icons kept on the bar, in order; the rest wait behind the arrow. Each is the ID Windows gives the icon. Set by dragging icons: see [Tray icons](taskbar.md#tray-icons) |
| `taskbar.trayIconSize` | `16` | Size of the tray icons and the network and volume glyphs on every bar, 12 to 32. Shrunk to fit a thin bar |
| `taskbar.trayOnAllMonitors` | `true` | The tray icons (the ones apps put next to the clock) on every bar, or only the main one. Live mode only: a preview has no tray icons |
| `taskbar.clockOnAllMonitors` | `true` | The clock and the network and volume button on every bar, or only the main one |
| `taskbar.showQuickSettingsButton` | `true` | The network and volume button. While it is on, Windows' own network and volume icons are left out of the tray |
| `taskbar.showCastButton` | `false` | The Cast button, which opens the Windows Cast panel (the one Windows+K opens) |
| `taskbar.castOnAllMonitors` | left out | The Cast button on every bar (`true`), or only the main one (`false`). Left out, it goes where the clock goes |
| `taskbar.showSeconds` | `false` | Seconds in the clock |

## Start menu

| Key | Default | Meaning |
| --- | --- | --- |
| `startMenu.width`, `startMenu.height` | `940`, `640` | Menu size |
| `startMenu.order` | left out | The three parts that sit side by side, from left to right: `apps`, `pinned` and `places`, each once, such as `["places", "pinned", "apps"]`. Left out, or with a part missing or named twice, the order is `apps`, `pinned`, `places`, or `places` first when `startMenu.placesSide` is `left`. A name that is not one of the three is an error: the file is not read until it is fixed, as with a misspelled choice anywhere in it |
| `startMenu.searchBox` | `top` | The search box above the three parts (`top`) or below them (`bottom`) |
| `startMenu.searchFiles` | `true` | The search also finds [files and folders by name](start-menu.md#using-it), from Windows' search index. `false` leaves them out. The switch is **Find files and folders too**, on the Start menu page of the settings window |
| `startMenu.showRecentApps` | `true` | The [recent apps](start-menu.md#recent-apps-and-files), the last ones opened from the menu, as many as `startMenu.recentAppsCount` says, above All apps while nothing is typed. `false` shows none, keeps none, and clears `startMenu.recentApps` when switched off in the settings window. The switch is **Recent apps**, on the Start menu page |
| `startMenu.showRecentFiles` | `true` | The [recent files](start-menu.md#recent-apps-and-files), the last ones from Windows' list of recent items, as many as `startMenu.recentFilesCount` says, above the list of apps. `false` shows none. Windows' own switch for recently opened items turns them off too. The switch is **Recent files**, on the Start menu page |
| `startMenu.recentAppsCount` | `4` | How many recent apps the menu shows, 1 to 12. The slider is next to the **Recent apps** switch |
| `startMenu.recentFilesCount` | `4` | How many recent files the menu shows, 1 to 12. The slider is next to the **Recent files** switch |
| `startMenu.recentApps` | left out | The apps last opened from the menu, newest first, up to twelve, written the way pins are. ClearStart writes it; left out until an app is opened |
| `startMenu.appsWidth` | `270` | Width of the list of apps, 200 to 420. A narrow menu narrows it further, to leave room for the pinned tiles |
| `startMenu.appearance`, `startMenu.tint` | `acrylic`, `#CC1C1C1C` | Menu background, written the same way as the taskbar's |
| `startMenu.takeOverWinKey` | `true` | Win key and Ctrl+Esc open this menu (live mode only) |
| `startMenu.pinned` | `null` | Pinned tiles. `null` follows what is pinned in Windows |
| `startMenu.followWindowsPins` | `true` | Pin here what gets pinned to Windows' own Start menu, as **Pin to Start** in File Explorer does. See [apps pinned in Windows](start-menu.md#apps-pinned-in-windows) |
| `startMenu.windowsPinsSeen` | left out | What was in Windows' Start menu when ClearStart last read it, so that only what is pinned there later comes over. ClearStart writes it. Taken out, the next read starts afresh and pins nothing |
| `startMenu.pinFolders` | `null` | The folders among the pinned tiles: each a `name`, the `items` in it (paths from `pinned`) and the `size` of its tile |
| `startMenu.tileSizes` | `null` | The size of each pinned tile that is not medium, by its path: `small`, `wide` or `large` |
| `startMenu.pinScale` | `100` | How big the pinned tiles are drawn, 70 to 150 percent |
| `startMenu.pinsPerMonitor` | `false` | Show on each monitor the pinned tiles chosen for it, its `startPins` under [`taskbar.monitors`](#per-monitor-settings). With `false`, every monitor shows them all |
| `startMenu.showPlaces` | `true` | The list of places. `false` leaves its column with only your name and the settings and power buttons |
| `startMenu.placesSide` | `right` | Which side of the menu the column is on, `right` or `left`, while `startMenu.order` is left out. The settings window does not change it any more: it writes `startMenu.order` |
| `startMenu.placesWidth` | `180` | Width of the column, 140 to 340. A narrow menu narrows it further, to leave room for the apps |
| `startMenu.placesRowHeight` | `36` | Height of one entry, 28 to 52. Its icon and name grow and shrink with it |
| `startMenu.placesShowIcons` | `true` | `false` shows names only |
| `startMenu.places` | Documents, Downloads, … | The entries, top to bottom, see [below](#places) |

## Weather

| Key | Default | Meaning |
| --- | --- | --- |
| `weather.show` | `true` | The weather on the bar |
| `weather.place` | empty | The chosen location's name, as shown in the panel |
| `weather.latitude`, `weather.longitude` | none | The chosen location. With neither set, nothing is fetched |
| `weather.units` | `auto` | `auto` (follows the Windows region), `fahrenheit` or `celsius` |
| `weather.showText` | `true` | The conditions in words next to the temperature |
| `weather.allMonitors` | `false` | On every bar, or only the main one |
| `weather.refreshMinutes` | `15` | How often to fetch, 5 to 240 |

## Updates

| Key | Default | Meaning |
| --- | --- | --- |
| `updates.checkAutomatically` | `true` | Ask GitHub after ClearStart starts or the PC wakes, and every four hours, whether a newer version is out. With `false`, nothing is sent unless you click **Check now** |
| `updates.installAutomatically` | `false` | Download a newer version as soon as an automatic check finds it, and install it once the PC has not been used for ten minutes. With `checkAutomatically` off, it downloads nothing |

What is sent, and how a download is checked before it runs, is in [Updates](updates.md).

## Per-monitor settings

`taskbar.monitors` holds what is different on one monitor, keyed by the monitor itself.
Each of `edge`, `size` (thickness), `startButton`, `hidden`, `pins`, `chosenPins` and `startPins`
is optional; anything left out follows the general setting. Icon sizes are the same on every bar.

```json
"monitors": {
  "ABC1234#5&1a2b3c4d&0&UID4352": { "edge": "top" },
  "DEF5678#5&1a2b3c4d&0&UID4353": { "edge": "left", "size": 64, "startButton": "corner", "pins": "none" },
  "GHI9012#5&1a2b3c4d&0&UID4354": { "pins": "chosen", "chosenPins": [ "C:\\Program Files\\Mozilla Firefox\\firefox.exe" ] },
  "DISPLAY5": { "hidden": true }
}
```

- A monitor's key is its model and the connector it is on, as Windows names them. Windows numbers
  the displays `DISPLAY1`, `DISPLAY2` and so on, but can number them another way after a monitor
  is turned off and on again; the monitor's own key stays the same, so its settings stay with it.
  ClearStart's log names the monitor on each display. ClearStart writes each `&` in a key as
  `\u0026`; both read the same.
- A display Windows gives no such name for is keyed by its number, as `DISPLAY5` is above.
- Older versions kept every monitor by its number. The first time ClearStart finds a monitor name
  for any display, it moves each display's entry to the monitor on that display then, and sets
  `taskbar.monitorsKeptByMonitor` to `true` so this happens once. An entry for a monitor that was
  not connected at that moment stays under its number, and is used only by a display with no
  monitor name: that monitor starts with the general settings.
- A monitor moved to another connector or graphics card is taken for a new one, and starts with
  the general settings.
- `"hidden": true` leaves the monitor without a bar. If every monitor says so, the main display
  keeps its bar anyway.
- `pins` is `all`, `chosen` or `none`.
- With `chosen`, the bar shows the pinned apps listed in `chosenPins`, each written exactly as
  `taskbar.pinned` writes it (or, while that is `null`, as the full path of the shortcut in the
  Windows pinned folder). The settings window and the menus fill the list in. It is kept while
  `pins` says something else, so going back to `chosen` brings the same ones back.
- `startPins` is the start menu's: the pinned tiles it shows on that monitor while
  `startMenu.pinsPerMonitor` is `true`, each written as `startMenu.pinned` writes it. A folder
  shows, with all its apps, when any of them is listed. Left out, the monitor shows every pinned
  tile, those pinned later too; an empty list shows none. ClearStart keeps the list in step with
  the pins: an app no longer pinned leaves it, and the rest of a folder joins it. It is kept while
  `startMenu.pinsPerMonitor` is `false`.

## Places

Each entry in `startMenu.places` has a `name`, a `target` and a `glyph`.

```json
"places": [
  { "name": "Documents", "target": "shell:Personal", "glyph": "\uE8A5" },
  { "name": "Projects", "target": "D:\\Projects", "glyph": "\uE8B7" },
  { "name": "", "target": "clearstart:divider", "glyph": "\uE8B7" },
  { "name": "Task Manager", "target": "taskmgr.exe", "glyph": "\uE9D9" }
]
```

- `target` is anything the Run box accepts: a folder, a program, a file, a web address, a
  `shell:` or `ms-settings:` location.
- `clearstart:run` opens the Run box itself.
- `clearstart:divider` makes the entry a thin line between two groups; its name and glyph are
  ignored.
- `glyph` is one character from the Segoe Fluent Icons font, written as its code.
