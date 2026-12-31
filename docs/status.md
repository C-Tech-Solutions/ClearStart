# Where it stands

[← Back to the README](../README.md)

ClearStart is at version 0.21.0 and is an early preview. This page says plainly what has been run,
what has not, and what is missing.

- [What has been run](#what-has-been-run)
- [Known problems in 0.21.0](#known-problems-in-0210)
- [What has not been run](#what-has-not-been-run)
- [Not confirmed by hand yet](#not-confirmed-by-hand-yet)
- [In 0.21.0, not run yet](#in-0210-not-run-yet)
- [Not there yet](#not-there-yet)

## What has been run

| | |
| --- | --- |
| **Preview mode** | Run on one desktop: Windows 11 25H2, four monitors at 100% scaling. |
| **Live mode** | Run on that desktop in the Windows taskbar's place, with a bar on each of the four monitors: hiding the Windows taskbar and putting it back on exit, your apps' tray icons on the bars, the hidden ones behind the arrow, dragging icons on and off the bar, and the Cast button. Win+arrow window snapping, and the Windows key raising the bars with the start menu over a fullscreen app, were checked by hand after signing in. Also run on a second PC, a laptop, first with one screen and then with two. |
| **Start with Windows** | The sign-in task has started ClearStart on that desktop after signing out and in again, and after a restart (see [Known problems](#known-problems-in-0210)). The tray, the weather and the list of apps started after the bars were on screen. |
| **Minimizing towards the bar** | On that desktop, with bars on the top, left and right edges of three monitors, windows shrank into their button on ClearStart's bar and grew back out of it, also after a bar was moved to another edge. ClearStart had started after Explorer there. Its log showed that Windows had Explorer's answer first and used ClearStart's, which came after it. |
| **Bars that another program minimizes** | On that desktop, with bars on the top, left and right edges of three monitors, another program minimized each bar, one at a time and all three at once. Each bar was back within a fiftieth of a second, in the same place and on top, the room it keeps on the desktop did not change, and the app in front kept the keyboard. The log had a line for each. A bar that was asked to minimize, as a title bar's button asks, stayed where it was. Win+M and Win+D left the bars alone. |
| **Panels on the clicked screen, and the battery** | On the laptop, with a second screen and bars on the bottom of both: quick settings and the notifications and calendar opened on the screen of the bar that was clicked, and Windows' battery icon showed ClearStart's tip and opened its panel, with each of the laptop's two batteries, both plugged in and on battery. On the four-monitor desktop, from bars on the top, left and right: both panels opened on the clicked bar's screen. In 0.15.0 they ran off the bottom of the two screens shorter than the main one; with a test build of 0.16.0's change, quick settings was made to fit them and the notifications opened in the same place every time, with the calendar showing (see [In 0.21.0, not run yet](#in-0210-not-run-yet)). Screens at different scaling and the battery icon's right-click menu have not been tried by hand. |
| **A taskbar on another edge** | On the laptop, a Windows taskbar on the top edge was moved to the bottom while ClearStart ran and put back on the top when it closed, including when Explorer did not close when asked and was ended and started again. |
| **The self-test** | `ClearStart.exe --selftest` draws about a hundred pictures of the bars, the start menu, the weather panel, the settings pages and the Start button designs, checks where things end up, and reports any error. It passes with no errors. |
| **The installer** | A build from before the updater was added was signed and run on that desktop without its pages on screen: installing, installing again over a running copy, adding Start with Windows, and uninstalling. The installed copy passed the self-test. An unsigned build of the 0.3.0 code was installed over a running copy the same way, with Start with Windows, and started ClearStart again. |
| **The release** | The [0.2.0 release](https://github.com/C-Tech-Solutions/ClearStart/releases/tag/v0.2.0)'s installer was built from the tagged commit and signed. After it was published, its signature, its version and its SHA-256 were checked against the checksum file and GitHub's own record. The program in it passes the self-test, and GitHub's answer about the latest release passes every check the updater makes. It has been downloaded from the release, installed and run on that desktop. |

## Known problems in 0.21.0

- **After a monitor is turned off and on, maximized windows can go under the side bars.** On one
  PC with four monitors and 0.12.0, the bars came back, but on the two monitors with a bar on the
  left or right edge, maximized windows went under the bar instead of stopping beside it. The main
  monitor, with its bar on the top, was fine. Windows had given those monitors' whole area back
  to the desktop while Explorer was still setting up its own taskbars there, and ClearStart did
  not look again afterwards. From 0.13.0 ClearStart keeps docking the bars again for half a
  minute after the displays change. On that PC with 0.13.0, the monitors were turned off and on
  again: one bar came back without its room, and ClearStart had won it back three seconds later.
  A wake from sleep has [not been run with it yet](#in-0210-not-run-yet).
- **After a restart, the Windows taskbar can show for a moment, and the bars can take a while.**
  On one restart with Start with Windows, ClearStart's program waited about ten seconds before it
  began, while Windows' virus scanner started, and the Windows taskbar showed a few times before
  the bars took over. Signing out and in again did not do this.
- **After an update, the Windows taskbar can show for a moment when the monitors wake.** Early
  startup stops the Windows taskbar being shown at all, but only for the ClearStart its loader
  started at sign-in. An update closes that copy and starts another, and so does closing ClearStart
  and starting it again; Explorer starting again ends it too. From then until the next sign-in,
  ClearStart hides the Windows taskbar only after Windows has shown it. On one PC with four
  monitors and 0.10.0 it flashed when the monitors woke, days after the last sign-in. Signing out
  and in brings the protection back. From 0.11.0 ClearStart also keeps the hidden taskbar
  see-through, so that it draws nothing in that moment; that has
  [not been run at a real wake](#in-0210-not-run-yet).
- **The bars wait for a newly started Explorer.** At sign-in, ClearStart gives Explorer three
  seconds before its own tray starts beside it; one that is crowded sooner stops snapping windows
  with Win+arrow. That adds up to three seconds before the bars are on screen.
- **Over an app running as administrator, the Windows key opens the Windows Start menu.** Some
  games run that way. Windows does not let ClearStart see the key there. A helper for it
  [has worked on one PC](#what-has-not-been-run). Setup has a box that installs it, but that box
  has not been run on a real PC yet.
- **Explorer starting again can turn early startup off.** On one PC on November 21, 2026,
  with 0.8.0, Explorer was restarted by hand in the middle of a session, and early startup was
  found turned off afterwards, with nothing left to start ClearStart at the next sign-in.
  Nothing on screen said so. From 0.9.0 a running ClearStart
  [puts it back](early-startup.md#recovery) and says so in the log, but that has not been run
  on a real desktop, and it does not cover a ClearStart that the loader itself started. If
  early startup is off after Explorer has restarted, run `ClearStart.exe --early-startup on`
  again, or run Setup again.
- **Ending the ClearStart that early startup started turns early startup off.** The loader
  takes that copy being ended by force, or crashing, for a failure and removes its entry. On one
  PC on December 12, 2026, with 0.21.0, that left nothing to start ClearStart at the next
  sign-in, and nothing on screen said so. After 0.21.0, the next ClearStart to start
  [turns Start with Windows on in its place](early-startup.md#recovery) and says so in the
  log; that has been checked on made-up values only. Early startup itself stays off until it is
  turned on again: run `ClearStart.exe --early-startup on`, or run Setup again.
- **The Windows taskbar can be where ClearStart did not look for it.** On one PC on December 13,
  2026, at the first sign-in after a Windows update (26300.10251), ClearStart 0.21.0 was started
  by hand and did not find Explorer's main taskbar, which Windows kept in another window band
  than the desktop's. It waited two minutes for it with no bars on screen, and closing it in
  that time left the main Windows taskbar hidden, until Explorer was restarted. After 0.21.0
  ClearStart finds a taskbar there. That has not been run against such a taskbar: after
  Explorer restarted, the taskbar was in the usual band again.
- **An empty place in the start menu that no tile can be dropped on.** With the pinned apps chosen
  for each monitor, a tile hidden on a monitor keeps its place, and with other tiles in its row and
  its column that place shows empty there. In 0.21.0 a tile dropped on it pushes the hidden tile,
  and the tiles after it, along, so the empty place only moves over. After 0.21.0 the dropped tile
  stays there and the hidden tile moves out of its way. The self-test checks that on a made-up
  monitor, in the menu and on the board in Settings; it has not been tried by hand.

## What has not been run

**Parts of live mode.** `ClearStart.exe --restore` after live mode has not been run. It has run
only while a preview was up, when uninstalling, and there was nothing to put back.

**Experimental early startup.** It was first tested on one PC on November 12, 2026. The loader and
Explorer guard ran at sign-in; the early candidates logged the bars on screen 8.7 to 9.7 seconds
after sign-in. A candidate built from the 0.3.0 code logged them 10.9 seconds after sign-in on a
cold boot, with Win+arrow and the Windows key working; most of the extra time is the wait for
Explorer above. The optional icon animation has not been tested at sign-in. First-frame
suppression across Windows builds, missing-file recovery, crash/hang recovery, sleep/resume, and
removal remain unverified. Setup turns it on unless its box is unticked; an update never does.
See [the isolated test plan](early-startup.md#validation-before-enabling-on-a-real-pc).

**Updating.** One installed copy updated itself from 0.3.0 to 0.4.0 on November 14, 2026: it
offered the release, downloaded it, checked its checksum and signature, ran Setup, and started
again as 0.4.0. Early startup was off on that PC, so an update that closes ClearStart while the
early-startup loader runs it has not been tried yet.

**The Windows key over apps running as administrator.** `ClearStart.WinKey.exe`, the helper for
it, works only from Program Files. A signed copy put there by hand was tried on one PC on
November 15, 2026, in two runs. Windows started it, and the Windows key opened ClearStart's menu
over Task Manager, which runs as administrator, and in a full-screen game. In the first run the
PC's keyboard stopped answering a few minutes after the game started, until it was plugged in
again. The cause was not found, and the second run, with the same game, had no such trouble. A
long session in a game has not been tried. Setup's box that puts the helper there, the
`--win-key-helper install` and `remove` commands, and its removal when ClearStart is uninstalled
have not been run on a real PC: each brings up Windows' question about administrator rights. The
self-test puts a stand-in in a folder of its own and takes it away again. See
[the start menu](start-menu.md#the-windows-key-over-apps-running-as-administrator).

**Other setups.** Other versions of Windows and display scaling above 100% have not been tried.

## Not confirmed by hand yet

These are written, and the self-test covers what it can of them, but nobody has yet confirmed each
one by clicking it on a real desktop:

- the search button opening **Windows Search**, and switching what it opens from its right-click
  menu and from the settings page;
- **Show desktop**;
- the battery icon's right-click menu (see [The battery](taskbar.md#the-battery));
- switching the output device and spatial sound from the volume menu;
- the weather's location search against the live service;
- hiding and showing a bar from the right-click menu;
- windows minimizing towards their button on ClearStart's bar when ClearStart started before
  Explorer (early startup), and after Explorer started again. Windows uses the answer of the
  program that registered last, so ClearStart registers again when Explorer has a new taskbar;
  that has not been watched on a desktop;
- choosing which pinned apps a bar shows, from the menus and from the chips on the Taskbar page;
- opening Windows' settings and tools from the start menu's search, and adding one to the
  places from its right-click menu;
- the list of places in the settings window: the icon sheet, the "Add…" menu and the file and
  folder pickers, and right-clicking a place in the start menu;
- dragging the start menu's pinned tiles to move them or make folders, dragging an app from the
  list onto the pins, dragging an app out of a folder's tray, renaming a folder at the top of its
  tray, and the tiles', folders' and tray's right-click entries;
- the start menu's motion with a real mouse: the icon floating under the pointer, flying to its
  place or back, the tiles sliding, and a folder's tray opening out of its tile (the self-test
  checks that it all comes to rest, and pictures it part of the way);
- resizing a pinned tile or folder from its right-click menu, dragging tiles of different sizes,
  and the **Pinned tile scale** slider;
- **Properties** on the start menu's right-click menus, which opens Windows' Properties window
  (the self-test checks when it is offered but opens no window);
- throwing the Start with Windows switch;
- how Windows shows the app icon on the program file and in Alt+Tab;
- the installer's **Start ClearStart now** at the end, which starts live mode.

## In 0.21.0, not run yet

These are in the code, and build, but have not been run on a real desktop yet, or only in part,
as each one says:

- **The bars on screen before they dock:** at a start, ClearStart draws its bars first and then
  docks them one at a time, so that Windows keeps their room on the desktop. Each bar used to wait
  for Explorer to give it its room before anything was drawn, up to two seconds a bar on a busy
  desktop. On the four-monitor desktop, at one start of a test build through Setup, the three bars
  were on screen two seconds after the program started, where the build before took seven and a
  half, and all three were docked at four and a half seconds. The log says when the bars are on
  screen, when each one docks and when all are docked. The self-test does not start the bars for
  real, and a start at sign-in has not been timed with it.
- **No lock-ups around the settings window:** opening the settings window, turning to a page for
  the first time and the first seconds after a start used to stop the bars answering for up to a
  second. Three causes were changed: Windows' accessibility reports for each new part of a window,
  the Start button's picture read in full and every settings page made at once, and the list of
  apps read on the bars' own thread. On the four-monitor desktop the settings window then opened in
  130 to 260 ms, where it took about a second, and the bars kept answering while the list of apps
  was read. The log says when the bars do not answer for 300 ms or more; at the start timed above
  they stopped once for 0.8 s, when the tray, the weather and the list of apps began.
- **How many recent apps and files:** a slider beside each switch under **Settings → Start menu →
  Recent** sets how many the menu shows, from 1 to 12, four unless changed. The self-test reads
  the counts from the settings file, keeps them between 1 and 12, and opens its own menu with one
  of each asked for: the newest app and the newest file show. The sliders have not been tried by
  hand.
- **Recent apps and files in the start menu:** while nothing is typed, the last four apps opened
  from the menu and the last four files from Windows' list of recent items are above All apps, each
  under a heading of its own, with a switch for each under **Settings → Start menu → Recent**. Both
  are on unless switched off. The self-test keeps apps in the order they are opened, each once and
  no more than twelve, and leaves out a pinned file. It tries a menu of its own with two apps of the
  list as the recent ones and made-up files in a folder of its own as the recent files: a folder,
  a file gone since and the same file twice are left out, the rows are in their order under their
  headings with every app after them, the arrow keys pass the headings by, typing shows the results
  alone, an app opened goes first, and each switch, on the menu and clicked on a settings page of
  its own, takes its rows away. It also reads the real list of recent items of the PC it runs on,
  and keeps only how many there are; the PC it was run on had none. A test build was tried by
  hand on a real desktop, and the recent apps showed under their heading. No real recent file
  has been shown yet, as the PC it was tried on keeps no list of recent items, and the switches
  have not been clicked by hand.

- **Setup's boxes, all ticked to begin with:** the box for the Windows-key helper is ticked like
  the other two, and Setup starts from ticked boxes every time it is run by hand, where it used to
  bring back what the last install had. That left **Start ClearStart when I sign in** unticked
  after an update, because the updater runs Setup with that box off. The installer script compiles.
  Setup's page has not been opened with this change, and no install has been run with it.
- **Apps pinned to Windows' Start menu:** an app pinned there while ClearStart runs, as **Pin to
  Start** in File Explorer pins it, is pinned in ClearStart's menu too, and **Bring them over** on
  the Start menu page pins the ones that were there before. ClearStart asks Windows for its list
  (`Export-StartLayout`) at the start and when Windows changes the files of its Start menu. The
  self-test reads a made-up answer, brings made-up pins over (each once, a shortcut to an app
  that is pinned already left out, and onto every monitor when the pins are chosen for each),
  follows a made-up list from one read to the next, and runs the watch on a folder of its own:
  one read after several changes, another when a change comes during a read, three more tries
  after a read that fails, and none after it is stopped. On one PC the same code read Windows'
  real list, outside ClearStart, in a third of a second. On the test PC, where the self-test is
  run from a remote command line, Windows gives no list, so the self-test has not read a real
  one. On that PC's real desktop ClearStart read Windows' real list when it started, and a
  made-up program pinned from File Explorer's right-click menu, by a script that clicks for
  real, was pinned in ClearStart's menu within four seconds. A test build was tried by hand, and
  the pin from File Explorer worked. **Bring them over** has not been confirmed on a real
  desktop.
- **Pinned apps on each monitor in the start menu:** with **Settings → Start menu → Choose the
  pinned apps for each monitor** on, the menu shows on each monitor the pinned tiles chosen for it,
  chosen on that page or in the menu's right-click menus. It is off unless switched on, there or
  from **Pinned apps on this monitor** in the menu between the pins. The self-test switches it on
  and off from that menu, checks that a tile unticked there with it off switches it on, hides tiles
  and a folder on one made-up monitor and checks that the others close up
  and that another monitor still shows them all, pins apps there by dragging them in from the list,
  moves one into and out of a folder, unpins one, shows them all again, and reads the choices back
  through the settings file. A test build with the right-click setup was tried by hand, and it
  worked.
- **A board to arrange the pinned tiles in Settings:** under **Settings → Start menu → Arrange the
  pinned apps**, the tiles can be dragged to new places, sized, unpinned and, with the pinned apps
  chosen for each monitor, dragged into a tray to hide them on one monitor. It replaced the line of
  chips for each monitor. It shows as many rows as the menu does without scrolling, and **Pin an
  app** above it pins an app from the list of apps, or any program found by browsing. The
  self-test drives it through the calls the mouse makes, on a settings page off the screen: a click
  choosing a tile, tiles dragged to new places and the others making way, a drag called off and one
  let go off the board, a size changed, tiles and a folder dragged into the tray and back out on the
  PC's own monitors, another monitor, **Show all**, a tile unpinned and a folder ungrouped, the rows
  for a menu with room for five and for one, and an app found by name in the list of apps to pin
  and pinned with Enter. A test build was tried by hand before the rows and **Pin an app**: the
  board then showed a row fewer than the menu until a tile was made large, and had no way to pin
  another app. A test build with those two was tried by hand and liked, but the rows over and
  under the board did not fit a narrow settings window. That was changed after, and has not been
  tried by hand.
- **Files and folders in the start menu's search:** from the second letter the search asks Windows'
  search index for files and folders by name, and shows up to eight below the apps and settings,
  each with **Pin to Start** on its right-click menu. It is on unless switched off in Settings →
  Start menu. The self-test checks what the index is asked, and the order of what it finds, on
  made-up names. It tries the menu with a finder of its own over files in a folder of its own:
  asked once when the typing pauses, an answer for what was typed before dropped, a file gone since
  left out, the right-click menus of a program, a document and a folder, a program pinned and
  unpinned from its menu, and a command that nothing else matches left for Enter. It clicks the
  switch for it on a settings page of its own, **Find files and folders too**, and sees that files
  are not looked for while it is off. It also asks the test PC's real index, and keeps only how
  many it found: none for a word no file has, in under half a second, and the three hundred it asks
  for, for a common two-letter beginning, in under two seconds. On another PC the same question,
  asked outside ClearStart, was answered in under half a second. On a test PC's real desktop a
  script that types and clicks for real found made-up files from the menu, opened one by a click
  and one by Enter, pinned and unpinned one from its right-click menu, and dragged one onto the
  pins. A test build was tried by hand, and the search worked. The switch has not been confirmed
  by hand.
- **Apps open on the clicked monitor:** an app opened from a bar's button, or from the start
  menu's tiles and list, opens on that monitor. Windows is asked to open it there, and for half a
  minute the app's new windows that open on another monitor are moved there. An app that keeps to
  one window brings its open window to the front instead, and when it does that within ten seconds
  of the click, that window is moved there too. It is on unless switched off in Settings → Taskbar.
  The self-test works out where a window goes on made-up monitors, and runs the watch on made-up
  windows: only the app's new windows move, each once, a later click of the same app wins, and
  nothing moves after half a minute or after a launch that failed. The open window an app brings
  up is moved once, but not when the app opened a new window, not after ten seconds, and not the
  one the closing start menu gives the focus back to. It also checks that with the switch off no
  monitor is asked for. A test build was tried by hand, and apps opened on the clicked monitor.
  The move of an app's open window was tried by hand with a desktop app from the Microsoft Store,
  and it did not move: its window was known only by its program file and its pin only by its
  Store app, so they never matched. A window that does not say which app it is now counts as the
  Store app its program belongs to, and the self-test checks that Windows' own Store apps give
  their app id and ClearStart none. A test build with that fix was tried by hand, with a desktop
  app from the Microsoft Store and an ordinary one, and both open windows moved to the clicked
  monitor.
- **The start menu as big as its pins:** the menu is only as wide and as tall as its pinned tiles
  need, up to the size set in Settings. Across, it loses the columns of tile places no tile
  reaches, so two medium tiles make the pinned part two tiles wide; the list of apps and the
  places keep their widths, and with nothing pinned the pinned part keeps its full width. Down, it
  is as tall as the rows of tiles need. How many tiles there are, their sizes and the tile scale
  all count. It stays tall enough for the places to show without scrolling, and never gets shorter
  than 420 px. It fits again when a tile is pinned, unpinned, moved or resized while it is open,
  and keeps its size while a folder is open, as a tray over it. The tiles sit on a grid and stay
  where they are dropped: dropped where another tile is, that tile and the ones after it move along
  a place, row by row, wrapping at the width the tiles take already, and rows and columns left empty
  close up, so tiles in one column make a menu one tile wide. Dragging near the right or bottom edge
  offers a spare column or row, which stays until the drag ends. A folder opens as a tray over the
  menu, about as many apps across as down, and an app dragged out of it closes it and can be dropped
  among the pins. The self-test fits menus with one tile to six rows of them, a large tile, tiles
  drawn bigger, the places, a folder and its tray, tiles in one column and a column left empty; it
  drops tiles in empty places, where others are and where they already are, bumps them along two
  across and one across, drags an app out of a folder's tray, resizes tiles, and checks that a tile
  made wide and tiles pinned in an open menu ask it to fit again. A test build of the grid was tried
  by hand on a desktop: dragging below the tiles made the menu jump between two heights, and a tile
  dropped between two others did not make room. Both were changed after that, and folders became
  trays. A test build with those changes was then tried by hand on the laptop and on that desktop,
  and it worked.
- **The start menu's layout:** all apps, the pinned tiles and the places can each go on the left,
  in the middle or on the right, the search box can go below them, and the list of apps has a width
  of its own, under **Settings → Start menu → Layout**. The self-test reads the new settings and
  settings files from before them, draws the menu in eight layouts and checks where each part and
  the search box end up, and clicks the rows on a settings page of its own. A test build was tried
  by hand on a desktop: the menu re-arranged with the rows, and searching, dragging a tile and
  opening a folder in the re-arranged menu, all worked. The drawing of the menu at the top of the
  Layout group, to drag the parts and the search box in, came after that. The self-test drags in
  it, lets go, calls a drag off and clicks without dragging, and checks the settings, the rows and
  where the drawing puts everything. A test build with the drawing was then tried by hand on that
  desktop too, and dragging in it worked. Two small changes to the drawing came after that test:
  a drag goes on when the page loads again, as it does after typing in a box for a place, and
  nothing slides with Windows' animation effects off. The self-test checks the first.
- **Panels on a shorter screen:** Windows makes quick settings and the notifications and calendar
  as tall as its main screen. Both now go in the corner of the clicked bar's work area, worked out
  from the work area alone, so they open in the same place every time; by a bar on the bottom, one
  in Windows' own corner, a little above the bar, is left there, as before. When quick settings is
  taller or wider than that work area, ClearStart makes it as tall or as wide as the work area, and
  the log says so. The notifications keep their height, because Windows does not lay them out again
  in a smaller window, and are lined up with the bottom so the calendar shows. A test build had
  quick settings made to fit on the four-monitor desktop: it laid itself out again and looked
  right. The notifications made smaller cut the calendar off there, which is why they are no longer
  resized. The self-test works the places out for made-up screens, and moves a window of its own as
  it would a panel. A test build of this code was then tried there: from the bars on the top, left
  and right, the notifications opened in the same place every time, lined up with the bottom, with
  the calendar showing. Quick settings was not opened again with that build, and neither panel has
  been tried by hand by a bar on the bottom with this code.
- **Apps installed or removed while ClearStart runs:** the start menu's list of apps, and its
  search, keep up with them. Up to 0.13.0 the list was read once, when ClearStart started, so an
  app installed afterwards could not be found until ClearStart started again. ClearStart now
  watches the Start menu folders, where programs add, rewrite and remove their shortcuts, and
  Windows' list of Store apps. Windows lists a new app a few seconds after its shortcut is written,
  so after a change ClearStart reads Windows' apps folder again every two seconds for half a
  minute, and once more a minute after the change, and adds and takes out the apps that came and
  went; the log names them. The self-test reads the folder again and checks that nothing changes,
  takes a Store app and a program out of its own list and puts them back, and runs the watch on a
  folder of its own. An app installed on the laptop while 0.14.0 ran came into the list, but only
  about half a minute later: 0.14.0 looked three seconds after the change, before Windows had
  listed the app (a test shortcut took Windows about 4.5 seconds), and then not again for 30
  seconds. With the looks every two seconds, a test shortcut on the laptop came into the list 5.3
  seconds after it was made and went 5.3 seconds after it was deleted; a real install has not been
  run with them yet.
- **Monitors keep their settings when Windows numbers them again:** each monitor's edge, size,
  Start button, pins and hidden bar are kept with the monitor itself, by its model and the
  connector it is on, not by the display number Windows gives it. Windows can number the displays
  another way after a monitor is turned off and on again, and the settings then went to the wrong
  monitors. Settings kept by number move, once, to the monitors on those numbers the first time
  ClearStart runs with this; a monitor not connected then starts with the general settings. The
  self-test numbers made-up monitors again and checks that each keeps its settings,
  and that every display on the test PC has a monitor name. On one PC with 0.12.0, Windows had
  numbered the displays again by a sign-in, and each bar came up on its own monitor. Windows has
  not numbered the displays again on a running ClearStart with it yet. A monitor moved to another connector or graphics card
  is taken for a new one.
- **A see-through Windows taskbar while it is hidden:** run on the laptop, on one screen, with
  early startup's loader not in charge. The hidden Windows taskbar was see-through. Another
  program showed it six times; ClearStart hid it again each time, and it was see-through every
  time. Closing ClearStart gave back a solid taskbar, and its strip of the screen matched the one
  from before. Tried by hand before that, a see-through Windows taskbar drew nothing while it was
  shown: its strip of the screen was the same, dot for dot, as with the taskbar hidden. A monitor
  waking, more than one monitor, Explorer showing its taskbar by itself, Explorer starting again,
  `--restore` after a copy that was ended without cleaning up, and Windows 10 have not been run
  with it. The self-test makes a window of its own see-through and solid again.
- **Dragging pinned apps along the bar:** the self-test drags them on a bar of its own, off
  screen, on a bottom bar and a side bar, on a bar that leaves a pin out, past either end, and
  with the drag broken off partway. Nobody has dragged a pin with a real mouse on a running
  ClearStart yet.
- **A Start button picture cut to a shape:** the self-test draws the button in each shape and
  checks it pixel by pixel, reads the new settings back, and drags the frame by a set distance.
  The frame has not been dragged with a real mouse yet.
- **Pins from the Windows taskbar:** the self-test reads the test PC's own list, in Windows'
  order with its Microsoft Store apps, and checks **Bring them over** on made-up lists, including
  apps that are pinned already. A new install on a PC, and the button clicked on a running
  ClearStart, have not been tried yet.
- **Checking for updates after a wake and every four hours:** the self-test checks when a check
  is due, on made-up times. It has not been watched through a real sleep and wake. Copies of
  0.9.0 and older still check once a day, so they can take up to a day to offer a new release.
- **A bar minimized again and again:** the bar comes back every time, and the log takes at most
  six lines a minute for each bar; the next minute's first line comes with a count of what was
  left out. The self-test minimizes a window of its own nine times in a row and checks that it
  comes back each time. It does not count the log's lines: its log was read by hand, and had
  six. No real bar has been minimized that often. A bar coming back has also not been tried
  during an Explorer restart, while a display is added or removed, or under a full-screen app.
- **The Cast button on the main bar only:** the choice under **Show the Cast button on** is
  drawn and checked by the self-test, on two bars. It has not been clicked on a real desktop yet.
- **The log's lines for what ClearStart opens:** written when Windows accepts a launch, opens
  the Run dialog, or reports a launch as cancelled. They have not been read back from a real
  desktop's log yet.
- **A slow Exit under early startup** gets 30 seconds to close before the loader stops it. The
  loader in 0.4.0 allowed five, which showing the Windows taskbar again on four monitors could
  take, and then turned early startup off.
- **Early startup staying on when Explorer starts again:** a running ClearStart that finds its
  early-startup entry gone once Explorer has settled turns early startup back on and says so in
  the log. The self-test checks when it does that, on made-up values, and its record of early
  startup being on, on a file of its own. No Explorer restart has been run with it, and a
  ClearStart the loader started is left out (see [Recovery](early-startup.md#recovery)).
- **Resizing a bar** changes only that bar while the mouse is down, and docks it once when it is
  let go. 0.2.0's resizing was choppy.
- **Moving a bar** keeps it open, instead of closing it and opening a new one. In 0.2.0 the
  Windows taskbar showed for a moment when a bar was moved or resized.
- **A taskbar on another edge with more than one monitor:** each monitor's bar goes on the edge
  that monitor's Windows taskbar had before it was moved.
- **A taskbar on another edge beside the early-startup Explorer:** a copy of ClearStart started by
  hand in the same session leaves the Explorer the loader started alone, as the loader's own copy
  does. An earlier build restarted it there: the screen went grey for about fifteen seconds, the
  taskbar came back on the top, and early startup was found turned off afterwards. Asking
  Explorer to close now gives up after five seconds rather than ten, then a second rather than five.
  With early startup on, the loader now puts the taskbar on the bottom just before it starts
  Explorer, at every sign-in, so that Explorer never has it on another edge. That has been checked
  on test values only; a real sign-in with the taskbar on the top has not been tried yet.
- **A taskbar edge chosen in Settings:** Windows 11 25H2 with 2026's updates (seen on build
  26200.9711) has the taskbar's position in Settings and keeps it as a setting of its own, which
  Explorer goes by. Earlier 0.3.0 builds changed only the older record: Explorer restarted, came
  back on the top with its strip of the screen empty, and the log said the taskbar had moved.
  ClearStart and the loader now change that setting, ClearStart checks where the taskbar's
  windows are before it says so, and it looks again when the taskbar leaves the bottom while it
  runs. This has been checked on test values only: neither the move without a restart nor a
  sign-in through the loader has been run on a real desktop with it yet.
- **Bars keep their room on the desktop after the displays change:** after monitors come back,
  from being turned off or from sleep, and after the bars open again for a new layout, ClearStart
  looks at each bar every two seconds for half a minute. A bar whose strip the desktop has taken
  back is docked again each time, and docked anew through Explorer if that has not helped after
  ten seconds; the log says when a bar had no room and when it got it back. Windows saying that a
  monitor's area changed starts the watch again. Monitors that wake also give each bar their new
  handle. The self-test runs the watch on made-up bars. On one PC with four monitors and 0.13.0,
  the monitors were turned off and on again: one bar came back without its room, was docked
  again, and had its room back three seconds later; the other bars kept theirs. A wake from
  sleep has not been run with it yet.
- **Startup migration and the startup switch** are serialized, including commands from Setup.
  The switch also recognizes an enabled Run-key fallback when an older task remains.
- **Uninstall stops if startup cleanup fails,** keeping the app files available for a retry.
- **Auto-hide changes require a readable saved original setting,** and shutdown waits for native
  hides and auto-hide changes before restoring Windows' taskbar.

## Not there yet

- **No jump lists** on the app buttons.
- **No volume slider of its own.** Clicking the volume glyph opens Windows' quick settings.
- **The start menu's own search does not search the web, or inside files.** It finds apps,
  commands, a set list of Windows settings and tools, and files and folders by name. For the
  rest, use the search button next to Start, which opens Windows Search.
- **Blurred and frosted look much alike.** How strong the blur is belongs to Windows.
- **Bars blink when some settings change.** Settings that change what the bars contain reopen
  all of them. Moving a bar or its Start button keeps the bar open, and lays out only what is on it
  again.
- **Web apps group with their browser.** Pinned apps are matched to their windows by program file,
  so apps installed from a browser share the browser's button.
- **Places have built-in icons only.** An entry in the list of places has one of the built-in
  icons, not the icon of the program or folder it opens.
