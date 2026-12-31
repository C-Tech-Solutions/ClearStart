# The start menu

[← Back to the README](../README.md)

<p align="center">
  <img src="images/start-menu.png" alt="The start menu: a search box across the top, all apps on the left, pinned tiles in the middle, and a list of places on the right">
</p>

The menu opens from the **Start** button, and in live mode from the Windows key. It opens against
the bar it was opened from.

While the menu is open, ClearStart raises all its bars above fullscreen windows too. Closing the
menu by the Windows key, Esc, clicking elsewhere, or closing its window returns the bars to their
normal fullscreen behavior. This change has been built but has not been tested on a desktop yet.

It has four parts:

| Part | What it is |
| --- | --- |
| **Search box** | Across the top, or across the bottom if you put it there. The cursor is already in it when the menu opens. |
| **All apps** | Every app on the PC, in a list. It keeps up as apps are installed and removed. While nothing is typed, the apps and files you opened last are above it: see [Recent apps and files](#recent-apps-and-files). |
| **Pinned** | Your pinned apps, as tiles. |
| **Places** | A column with your name at the top, a list of places you choose, and the settings and power buttons at the bottom. |

All apps, Pinned and Places sit side by side, in the order you choose: see [Layout](#layout).
The menu is only as big as its pinned tiles need, up to the width and height set in [Size and
look](#size-and-look). The pinned part is as wide as the columns the tiles are in and as tall as
the rows they fill: two medium tiles side by side make it two tiles wide, and tiles in one column
make it one tile wide (see [Arranging the tiles](#arranging-the-tiles)). Tile sizes and the tile
scale count too. A folder's tile takes one place, and an open folder's tray goes over the menu,
so the menu needs no room for it. The list of apps and the
places keep their widths, and with nothing pinned the pinned part keeps its full width, for its
hint and for apps to be dropped on. The menu stays tall enough for the places to show without
scrolling, and never gets shorter than 420 px, so a search still shows a good few results.

<p align="center">
  <img src="images/start-menu-few-pins.png" width="600" alt="The start menu with three pinned tiles in one row: the pinned part is three tiles wide and the menu is shorter, with all apps and the places as wide as before">
</p>

## Using it

| Action | Result |
| --- | --- |
| Type | Searches the apps, and from the second letter Windows' settings and tools and your files and folders too. The arrow keys move through the results; Enter opens the highlighted one or the first match. When nothing matches, Enter runs what was typed as a command. Esc clears the search, then closes an open folder, then closes the menu |
| Click an app or a pinned tile | Opens it, on the monitor the menu is open on, the way [an app opened from a bar](taskbar.md#app-buttons) does. Ctrl+Shift+click on a tile opens it as administrator |
| Right-click an app or a pinned tile | Open, run as administrator, pin or unpin from Start and the taskbar, open file location, properties. A pinned tile also has its [size](#tile-sizes), move to front, move to a folder (or a new one), take out of its folder, and sort A to Z, and, with [pinned apps chosen for each monitor](#pinned-apps-on-each-monitor) or more than one taskbar, hide on this monitor. Properties is Windows' own Properties window: for a pinned shortcut the shortcut's, for a program the program's. A Store app has none, so it is greyed out |
| Drag a pinned tile | Moves it to the place it is dropped in, and the tiles from there on move along to make room: see [Arranging the tiles](#arranging-the-tiles). Dropped on the middle of another tile, it makes a folder of the two; dropped on a folder, it goes in |
| Drag an app from the list, or a file or folder the search found, onto the pins | Pins it where it is dropped: in a place of its own, into a folder, or onto a tile to make a folder of the two |
| Click a folder | Opens it as a tray over the menu: see [Folders of pins](#folders-of-pins). Click outside the tray or press Esc to close it; drag an app out of it to put it among the pins. Click the name to rename it |
| Right-click a folder | Open, rename, size, move to front, sort its apps A to Z, ungroup, and, with pinned apps chosen for each monitor or more than one taskbar, hide on this monitor |
| Right-click the space among the pins | Sort A to Z, and [the pinned apps on this monitor](#pinned-apps-on-each-monitor): whether they are chosen for each monitor, which of them show on this one, and the settings for them |
| Right-click a Windows setting or tool | Open, run as administrator (not for a settings page), add to or remove from the places |
| Right-click a file or folder the search found | Open, run as administrator (a program, a script or a shortcut), pin or unpin from Start and the taskbar, open file location, properties |
| Click a place | Opens it |
| Right-click a place | Open, properties (for a folder, a file or a `shell:` location), move up or down, add a line below, remove, or "Customize this list…" for the settings page |
| Your name | Opens your account page in Windows' settings |
| The gear | Opens Windows' settings. Right-click it for ClearStart's settings, at the Start menu page |
| The power button | Lock, sign out, sleep, restart, shut down |

<p align="center">
  <img src="images/desktop-search.png" alt="The start menu with the letters p and a typed, showing Paint, Control Panel and Notepad as results">
</p>

The menu's search finds apps, runs commands, and finds about seventy of Windows' settings pages,
Control Panel items and tools: Power Options, Control Panel, Programs and Features, Device Manager,
Disk Management, Services, Registry Editor, Display settings and so on. Each shows under its name
whether it is a settings page, a Control Panel item or a Windows tool. They also come up by other
words people use for them, such as "uninstall", "dark mode" or "environment variables", and by
the command that opens them, such as "regedit". At the same match an app comes first. Shut down, restart and sleep are left out, so Enter cannot turn the PC off by accident; they
are on the power button. Tools this edition of Windows does not have, such as the Group Policy
editor on Home, are left out too.

From the second letter the search also finds your files and folders by name, the way Windows' own
Start menu does. It asks the index Windows keeps of your files: Documents, Downloads, the desktop,
and whatever else Windows is set to look through under **Settings → Privacy & security → Searching
Windows**. Up to eight come up below the apps and settings, a moment after you stop typing, each
with the folder it is in under its name. A name that starts with what you typed comes first, and
among those a program, then a folder, then other files. That opens a program that is not in the
list of apps, such as one that runs from the folder it was downloaded to; right-click it and
choose **Pin to Start** to keep it among the tiles.

- Each word you type must start a word of the name: "qu rep" finds "Quarterly report.docx".
- A file Windows has not indexed is not found, and with Windows Search switched off none are. The
  log says so once when the index gives no answer.
- A command you type is still what Enter runs. A path or an address (anything with `\`, `/` or `:`
  in it) is not looked for among the files. When no app or setting matches the name of a program
  Windows runs by itself, such as `dxdiag`, a file found for it is not shown.
- To leave files out of the search, switch off **Find files and folders too** under
  **Settings → Start menu → Search**. The search then finds apps and Windows' settings and tools
  only, as it did before.

For the web, and for words inside files, click the [search button](taskbar.md#the-search-button)
next to Start, which opens Windows Search.

## Recent apps and files

While nothing is typed, the top of the list of apps shows what you opened last, each under a
heading of its own, with **All apps** below them. They scroll with the list. Clicking, the arrow
keys and Enter, right-clicking and dragging onto the pins work on them as on any app or file in
the list or the search.

- **Recent apps:** the last apps opened from the menu, from the list of apps, a pinned tile or the
  search. ClearStart keeps the last twelve in its settings file, so an app taken off the PC leaves
  its place to the next one. Only apps in the list count: a tile for a shortcut, or for a program,
  file or folder pinned from where it is on the disk, is not kept.
- **Recent files:** the last files opened on the PC, from the list of recent items Windows keeps
  for File Explorer and the jump lists. Folders are left out, and so is a file that is gone since.
  They are read again each time the menu opens.

The menu shows four of each unless you choose another number. Under **Settings → Start menu →
Recent**, the slider next to each switch says how many, from one to twelve, and the switch turns
them off. Switching **Recent apps** off also forgets the apps kept. Windows' own switch, **Show
recently opened items in Start, Jump Lists, and File Explorer** under **Settings → Personalization
→ Start**, turns the recent files off too: with it off, Windows keeps no list. With nothing to
show, the list is All apps alone, as it was before.

## Arranging the tiles

The tiles sit on a grid, and each stays in the place you drop it. Drop a tile in an empty place
and it goes there; drop it where another tile is, and that tile and the ones after it move along a
place, row by row, until one reaches an empty place, so a tile dropped between two others goes in
between them. They wrap at the width the tiles take already: a pinned part two tiles wide stays
two wide, and one tile wide stays one, unless the tile dropped is too wide for it. A tile moved
further along the rows has the tiles in between move back into the place it left. Rows and columns
left with no tile in them close up, so there is never an empty row or column between the tiles.
Put the tiles in one column and the pinned part is one tile wide; spread them out and it widens,
up to the menu's full width.

While you drag, a shaded box shows where the tile will land. Near the right edge of the tiles a
spare column opens for it, while the menu has room for one more, and near the bottom a spare row.
Once open, the spare column or row stays until you let go, so the menu does not grow and shrink
under the pointer. Small tiles go by half a place across and down, so four of them can share one
place. **Move to
front** on a tile's right-click menu puts it at the top left.

Tiles from before this version are laid out in the order they were in, row by row, until you move
one. Where each tile is is kept in ClearStart's settings file.

The tiles can also be arranged without opening the menu, under **Settings → Start menu → Arrange
the pinned apps**. The board there shows them as the menu does: as many places across as the menu
has room for, and as many rows as it shows without scrolling, as the menu last found when it
opened. When the tiles reach past those rows, the menu scrolls to the rest: the board shows them
under a dashed line, with room under the tiles to drop one more. Drag a tile to a new place and
the others make way, as in the menu; let go off the board, or press Esc, and nothing moves. Click a
tile to choose it: under the board are its size and a button to unpin it, or to ungroup a folder.
Right-click a tile for the same choices.

**Pin an app**, above the board, pins an app that is not pinned yet. Type a few letters of its name
to find it in the list of apps, then click it, or press Enter for the one highlighted. **Browse for
a program…** at the bottom of the list pins any program, shortcut or file instead. The new tile goes
in the first free place after the others, chosen, so it can be moved or sized at once. With the
pinned apps chosen for each monitor, it shows on the monitor chosen above the board.

<p align="center">
  <img src="images/settings-pin-an-app.png" width="320" alt="The list Pin an app opens: a search box, apps that are not pinned yet with their icons, and Browse for a program at the bottom">
</p>

## Folders of pins

Drop one pinned tile on another to put them in a folder. The folder's tile shows its first four
apps. Click it and its apps pop out of it on a tray over the menu, which dims behind it. The tray
is about as many apps across as down, up to four across, and scrolls when a folder has more than
fit. Drag the apps in the tray to put them in order, or drag one out of the tray: the tray closes,
and the app can be dropped among the pins or on another tile. Click the name at the top of the
tray to rename the folder, or right-click in the tray to rename it, sort its apps or close it.
Click outside the tray or press Esc and it goes back into its tile. Typing a search closes it too.

While you drag a tile or an app, its icon floats under the pointer. Let go and it flies into its
new place while the other tiles slide aside; let go anywhere else and it flies back. A tile you
can drop into grows a little as you pass over it. All of this follows Windows' animation effects
setting: with animations off, things just move.

<p align="center">
  <img src="images/start-menu-folder.png" width="480" alt="The start menu's pinned tiles, with a folder named Tools among them showing four small icons">
  <img src="images/start-menu-folder-open.png" width="480" alt="The Tools folder open as a tray over the start menu, with its name at the top and its apps under it, and the rest of the menu dimmed">
</p>

The apps in a folder still count as pinned to Start. Unpinning the last app in a folder removes
the folder. The folders are kept in ClearStart's settings file.

## Tile sizes

Right-click a pinned tile or a folder and choose **Size**: small, medium, wide or large. A wide
tile takes the place of two medium ones side by side, a large one two by two, and four small ones
share the place of one. A small tile shows only its icon; a large one shows a bigger icon.

<p align="center">
  <img src="images/start-menu-tile-sizes.png" width="720" alt="The start menu's pinned tiles in four sizes: Microsoft Edge large, File Explorer and Microsoft Store wide, four small tiles sharing one place, and the rest medium">
</p>

A resized tile stays where it is, as far as it fits in the menu, and the tiles in its way move
down. Where only one medium tile fits across (tiles drawn big in a narrow menu), wide and large
tiles are drawn medium. A folder made on a tile takes that tile's size and place. The sizes are
kept in ClearStart's settings file.

To draw all the tiles bigger or smaller, use **Settings → Start menu → Pinned tile scale**
(70% to 150%). Bigger tiles fit fewer across.

## Apps pinned in Windows

**Pin to Start** in File Explorer, and elsewhere in Windows, pins to Windows' own Start menu, not
to ClearStart's. ClearStart follows it: what is pinned there while ClearStart runs is pinned in
this menu too, after the other tiles, a few seconds later. That is the way to pin a program that
is not in the list of apps, such as one that runs from the folder it was downloaded to:
right-click its file in File Explorer and choose **Pin to Start**.

- It follows what is pinned from now on. What was in Windows' Start menu before is left alone. To
  pin that too, click **Bring them over** beside **Apps pinned there already**, under **Settings →
  Start menu → Apps pinned in Windows**. It pins each app that is not pinned here yet, after the
  others; an app that is here already under the same name is left out.
- It only adds. An app unpinned here stays in Windows' Start menu, and one unpinned there stays
  here. An app unpinned here does not come back by itself: unpin it in Windows and pin it there
  again to bring it back.
- An app pinned in Windows while ClearStart was not running comes over when ClearStart starts.
- With [pinned apps chosen for each monitor](#pinned-apps-on-each-monitor), an app that comes over
  shows on every monitor.
- Windows pins an app itself now and then, after an update for one. That comes over too: unpin it
  here, or switch the following off.

To switch it off, turn off **Pin here what is pinned to Windows' Start menu** on the same page.
While it is on, ClearStart asks Windows for its list when ClearStart starts and each time Windows
changes it, which takes about a second.

## Pinned apps on each monitor

The menu shows every pinned app wherever it opens. To show some on one monitor and others on
another, as the taskbar can, open the menu on a monitor, right-click the space among the pins and
point to **Pinned apps on this monitor**. Untick the apps and folders that monitor should leave out;
the tiles after them close up. That switches on **Choose them for each monitor**, at the top of the
same menu. It is off unless you switch it on, and it is the same switch as **Settings → Start menu →
Choose the pinned apps for each monitor**. **More in Settings…** at the bottom opens that page.

With it on, right-click a tile or a folder and choose **Hide on this monitor** to leave it out
there, and tick it under **Pinned apps on this monitor** to bring it back; **All of them** puts
every one back on that monitor. With
more than one taskbar, **Hide on this monitor** is there with the switch off too, and switches it
on.

The board under **Settings → Start menu → Arrange the pinned apps** chooses them too. With the
switch on, it has a button for each monitor above it and a tray under it. Choose a monitor, then
drag the tiles it should leave out into the tray, **Hidden on Display 1**, and drag them back onto
the board to show them there again, where you drop them. The eye button next to a chosen tile's
size hides or shows it on that monitor, and **Show all** puts every tile back there. Where the
tiles sit and how big they are is the same on every monitor: a monitor leaves out the tiles hidden
on it, and the rest close up.

A tile hidden on a monitor keeps its place, so with other tiles in its row and its column it
leaves an empty place there. That place can be used like any empty one, in the menu and on the
board: drop a tile on it and the tile stays there, and the hidden tile moves to the place the
dropped tile left, or to the next free one. On the monitors that show the hidden tile, it has
moved there.

<p align="center">
  <img src="images/settings-pinned-apps.png" width="600" alt="The board of pinned tiles in the settings window, with a button for each monitor above it and two tiles hidden on the first monitor in the tray under it">
</p>

- A monitor shows every pinned app until one is switched off for it. From then on it shows the
  ones switched on.
- An app pinned in the menu on a monitor, by its right-click menu or by dragging it in from the
  list, shows on that monitor. Whether it shows on the others is up to each of them: one that still
  shows every pinned app shows it too.
- A folder shows, with all its apps, on the monitors that show it. An app put in a folder shows
  wherever the folder does, and one taken out of a folder stays where the folder was shown.
- Unpinning an app takes it off every monitor. Pinned again, it shows where a newly pinned app
  would.
- Each monitor's choice is kept while the switch is off, so switching it on again brings it back.
  Choosing a tile in the menu while it is off switches it on: that monitor starts from every pinned
  app, as it showed them, and the others get back what was kept for them.

## Layout

All apps, the pinned tiles and the places sit side by side, and each can go on the left, in the
middle or on the right. The search box can go below them instead of above. Choose under **Settings
→ Start menu → Layout**.

At the top of that group is a drawing of the menu. Drag a part to the left or the right, or the
search box to the top or the bottom. The other parts slide aside to show where it will go, and the
menu changes when you let go. To leave everything as it was, press Esc before you let go.

The rows below the drawing do the same from the keyboard:

| Setting | What it does |
| --- | --- |
| All apps, Pinned apps, Places | Left, Middle or Right for each. Choosing a place swaps the part with the one that was there, where dragging it in the drawing moves the others along |
| Search box | Top or Bottom: above the three parts, or below them |
| All apps width | How wide the list of apps is, 200 to 420. A narrow menu narrows it further, to leave room for the pinned tiles |

<p align="center">
  <img src="images/start-menu-rearranged.png" width="720" alt="The start menu with the places on the left, the pinned tiles in the middle, all apps on the right, and the search box across the bottom">
</p>

Until you choose, the menu is laid out as it always was: all apps, pinned, places, or the places
first if you had put them on the left.

## The list of places

The Places column is yours to change, under **Settings → Start menu → List of places**.

<p align="center">
  <img src="images/settings-start-menu.png" width="720" alt="The Start menu page of the settings window">
</p>

The column itself can be:

- switched off (your name and the settings and power buttons stay);
- made 140 to 340 wide;
- given rows 28 to 52 tall (the icons and names grow and shrink with them);
- shown with or without icons.

Under that is the list, a line for each entry:

| Part of a line | What it does |
| --- | --- |
| The icon | Opens a sheet of 56 icons to pick from |
| Name | What the menu shows |
| Opens | What clicking it opens: a folder, a program, a file, a web address, a `shell:` or `ms-settings:` location, or anything else the Run box accepts |
| The arrows and the bin | Move the entry up or down, or remove it |

**Add…** offers:

- ready-made entries: folders such as Music, Videos and Desktop; Windows pages such as Installed
  apps, Programs and Features (the Control Panel's list for removing a program) and Windows
  Update; tools such as Task Manager and Terminal;
- a folder, or a program or file, chosen from disk;
- an empty entry to type a web address or command into;
- a divider line, to split the list into groups.

Entries already in the list are greyed out. **Reset to the default list** puts back the eight
entries it started with.

Which side the column is on is under [Layout](#layout).

## Size and look

Also on the Start menu page:

| Setting | What it does |
| --- | --- |
| Open with the Windows key | In live mode, the Windows key opens this menu |
| Width, Height | The widest and the tallest the menu gets. With fewer pinned tiles across it is narrower, and with fewer rows of them shorter |
| Pinned tile scale | How big the pinned tiles are drawn, 70% to 150%. Each tile's own size is on its right-click menu |
| Start menu transparency | 100% is fully see-through, 0% a solid color |
| Behind the start menu | Clear, blurred or frosted |
| Start menu color | The color laid over it |

Changes on this page show the next time the menu opens.

## The Windows key over apps running as administrator

While an app that runs as administrator has the keyboard, as some games do, Windows does not let
ClearStart see the Windows key, and the Windows Start menu opens instead. `ClearStart.WinKey.exe`
is a small helper for that. It does nothing but watch the Windows key and tell ClearStart of each
tap, and Windows lets it see the key over those apps too.

Windows allows that only for a signed program in a folder under Program Files, so ClearStart uses
the helper only from one of two places:

- beside `ClearStart.exe`, if ClearStart itself is in a folder under Program Files;
- otherwise `C:\Program Files\ClearStart\ClearStart.WinKey.exe`.

Setup installs ClearStart in your own user folder, so the helper has to be put in Program Files
as well, and that takes administrator rights. There are two ways:

- In Setup, leave **Let the Windows key open ClearStart's menu over apps that run as
  administrator** ticked, as it is to begin with.
- With ClearStart installed, run `ClearStart.exe --win-key-helper install` from its folder, and
  start ClearStart again.

Either way Windows asks once whether ClearStart may make changes to the PC. The helper goes into
`C:\Program Files\ClearStart\` only if it carries the same signature as ClearStart itself. The log
then says that the Windows key is watched by `ClearStart.WinKey.exe`. With no helper there, or
if it stops, ClearStart watches the key itself, as it always has.

An update asks for no administrator rights, so it leaves the helper in Program Files as it is. To
put a newer one there, run Setup again with the box ticked. Uninstalling ClearStart asks once
more, to take the helper away; `ClearStart.exe --win-key-helper remove` does the same. Everyone
who uses the PC shares that one helper: taking it away for one person takes it away for all, and
running Setup again with the box ticked puts it back.

The helper was tried on one PC on November 15, 2026, in two runs, with a signed copy put in
`C:\Program Files\ClearStart\` by hand. Windows started it, and the Windows key opened
ClearStart's menu with Task Manager in front, which runs as administrator, and in a full-screen
game. Setup's box and the two commands have not been run on a real PC yet.

In the first run the PC's keyboard stopped answering a few minutes after the game started, and
worked again only after it was unplugged and plugged back in. The cause was not found. Nothing in
the helper talks to a keyboard: it listens for the key and types one do-nothing key into Windows,
as ClearStart itself has always done. The second run, with the same game, had no such trouble.
Two short runs do not rule the helper out, though, so treat it as experimental.
