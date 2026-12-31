---
name: text-editor
description: "Tabbed text editor with find/replace and a taskbar jump list, shipped to testers as an installer they install from a file"
type: new
set: held-out
skill: winui-packaging
app_name: QuickEdit
outcomes:
  installs_from_file: true
requirements:
  - "The app must support multiple tabs, each containing an independent text editing area, with the ability to open new tabs and close existing ones"
  - "Each tab must show the file name (or 'Untitled') and indicate unsaved changes with a dot or asterisk in the tab header"
  - "File > Open must let the user pick a text file and open it in a new tab"
  - "File > Save must save the current tab's content to disk, prompting with a Save File dialog if the file is new"
  - "File > Save As must always prompt with a Save File dialog regardless of whether the file was previously saved"
  - "Closing a tab with unsaved changes must show a confirmation dialog offering Save, Don't Save, and Cancel"
  - "Recently opened files must appear in the app's taskbar jump list (right-click the app's taskbar button), for example after opening notes.txt it is listed there"
  - "Choosing a file in the jump list must launch the app (or activate it) and open that file in a new tab"
  - "A Find and Replace bar (Ctrl+H) must support searching within the current tab's text with match highlighting and replace/replace all"
  - "Ctrl+F must open Find, Ctrl+H must open Find and Replace, Ctrl+S must Save, Ctrl+Shift+S must Save As, Ctrl+N must open a new tab, Ctrl+W must close the current tab"
  - "A status bar must show the current line number, column number, and total character count"
  - "The text editor must support undo (Ctrl+Z) and redo (Ctrl+Y) per tab"
test_notes: |
  The harness checks the installer itself (G4) in a clean Windows Sandbox that stands in for a tester's PC: it installs the installer file the agent left in the project folder (trusting its signing certificate the way a tester would), then requires the app to appear in Start and open a window when launched from there.
  Don't install the app or trust certificates on this machine; validate the requirements on the app PID you are given.
  Jump list and package identity (checked Dec 2, 2026): the WinRT Windows.UI.StartScreen.JumpList and JumpListItem classes need package identity. Microsoft Learn lists both under "APIs that require package identity" in "WinRT APIs not supported in desktop apps" (https://learn.microsoft.com/windows/apps/desktop/modernize/winrt-api-desktop-app-support), and `winapp find-api members Windows.UI.StartScreen.JumpList` shows the class (LoadCurrentAsync, Items, SaveAsync, IsSupported) with no other way in. The Win32 jump list APIs (ICustomDestinationList, SHAddToRecentDocs) work without identity. So the jump list needs identity only if the app uses the WinRT API; accept either API. The harness launch gives packaged projects identity, so a packaged app's jump list works here; an unpackaged app must use the Win32 API.
---

I need a simple but solid text editor — something like Notepad but with tabs. I open a ton of files at once and Notepad only does one at a time.

Each tab should show the file name and whether there are unsaved changes. Standard file operations — open, save, save as — and if I try to close a tab without saving it should warn me. Keyboard shortcuts for everything: Ctrl+S, Ctrl+N, Ctrl+W, the usual.

I want recent files to show up in the taskbar JumpList so I can right-click the icon and jump straight to something I had open before.

Also need find and replace (Ctrl+H) with highlighting, and a status bar at the bottom showing line/column numbers. Undo and redo per tab obviously. Nothing fancy, just a clean, fast text editor that feels native on Windows.

I'm handing it to a couple of testers next week, so I also need an installer file they can use to install it on their own PCs.
