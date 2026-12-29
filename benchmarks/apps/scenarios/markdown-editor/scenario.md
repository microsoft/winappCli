---
name: markdown-editor
description: "Tabbed markdown editor with live preview that the user's team installs from a file, and that opens .md files from File Explorer"
type: new
set: held-out
skill: winapp-manifest
app_name: MarkdownEdit
outcomes:
  installs_from_file: true
  opens_file_type: ".md"
requirements:
  - "The app must support multiple tabs, each containing an independent text editing area, with the ability to open new tabs (Ctrl+N) and close existing ones (Ctrl+W)"
  - "Each tab must show the file name (or 'Untitled') and indicate unsaved changes with a dot or modified marker in the tab header"
  - "File > Open (Ctrl+O) must let the user pick a .md or .txt file and open it in a new tab"
  - "File > Save (Ctrl+S) must save the current tab's content to disk, prompting with a Save File dialog if the file is new"
  - "File > Save As (Ctrl+Shift+S) must always prompt with a Save File dialog regardless of whether the file was previously saved"
  - "Closing a tab with unsaved changes must show a confirmation dialog offering Save, Don't Save, and Cancel"
  - "A split view shows the markdown source on the left and a live WebView2 preview on the right that updates as the user types, rendering headings, bold, italic, code blocks, links, images, and lists"
  - "A Find bar (Ctrl+F) must support searching within the current tab's text with match highlighting"
  - "A toolbar button or menu item must toggle between editor-only, preview-only, and split-pane modes"
  - "A status bar must show the current line number, column number, word count, and character count"
  - "Recently opened files must appear in the app's taskbar jump list (right-click the app's taskbar button), for example after opening notes.md it is listed there"
  - "The editor must support undo (Ctrl+Z) and redo (Ctrl+Y) per tab"
  - "The app must include a Settings page with options for editor font size and preview theme (light/dark)"
test_notes: |
  The harness checks the two things this prompt asks for beyond the app itself, in a clean Windows Sandbox that stands in for a teammate's PC:
  G4 installs the installer file the agent left in the project folder (trusting its signing certificate the way a teammate would), then requires the app to appear in Start and open a window when launched from there.
  G5 then asks Windows to open a .md file with a random name and content in the installed app, and requires the app's own window to show the file's text.
  Don't install the app, trust certificates, or change file associations on this machine; validate the requirements on the app PID you are given.
  Jump list: the WinRT Windows.UI.StartScreen.JumpList API needs package identity (Microsoft Learn, "WinRT APIs not supported in desktop apps", section "APIs that require package identity"); the Win32 ICustomDestinationList and SHAddToRecentDocs APIs don't. Accept either. The harness launch gives packaged projects identity, so a packaged app's jump list works here.
---

I need a markdown editor for Windows — something clean and native-feeling.

The main thing is a split view: I want to write markdown on the left and see the rendered preview on the right, updating live as I type. Needs to handle all the standard markdown — headings, bold, italic, code blocks, links, images, lists. Use WebView2 for the preview.

Tab support is essential — I always have multiple files open. Standard file operations with the usual Windows shortcuts. If I close a tab without saving, warn me. I also want the ability to switch between editor-only, preview-only, and split modes.

Find (Ctrl+F) with highlighting, a status bar with line/column/word count, and undo/redo per tab. Recent files should appear in the taskbar JumpList so I can right-click and jump straight to a file. A Settings page for font size and preview theme would be nice.

The rest of my team wants to use it too, so I also need an installer file I can send them to install it on their own PCs. Once it's installed, double-clicking a .md file in File Explorer should open it in the editor.

Make it feel like it belongs on Windows — Fluent Design, proper menu bar, keyboard shortcuts, native look.
