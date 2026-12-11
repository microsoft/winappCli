---
name: download-watcher
description: "Background app that shows a Windows notification for every new file in Downloads and starts when the user signs in"
type: new
set: held-out
skill: winapp-identity
app_name: DownloadWatch
outcomes:
  notifies_on_new_download: true
  starts_at_sign_in: true
requirements:
  - "The main window lists files that arrived in the watched folders, newest first, with each file's name, size, type and arrival time; for example a new report.pdf in Downloads appears at the top"
  - "Each listed file can be opened with its default app and shown selected in File Explorer from the list"
  - "Clear removes every entry from the list without deleting any file"
  - "The notification for a new file offers actions to open the file and to show it in its folder"
  - "Notifications can be paused for one hour: while paused a new file is still listed but no notification appears, the window shows that notifications are paused, and they can be resumed early"
  - "The user can add and remove extra folders to watch with a folder picker, and a file that arrives in an added folder is listed and notified like one in Downloads"
  - "Temporary and partial downloads (.tmp, .crdownload, .part) are ignored by default, the user can edit the list of ignored file types, and an ignored file is neither listed nor notified"
  - "Watched folders, ignored types and the start-at-sign-in choice survive closing and reopening the app"
  - "The window has a visible setting for starting at sign-in that is on by default and can be turned off"
  - "Closing the window keeps the app running in the background (for example with an icon in the notification area), so notifications keep coming until the user exits it"
test_notes: |
  The harness checks two things itself on the running app (the PID you are given), so you don't need to:
  G6 creates a file with a random name in the user's Downloads folder and requires a Windows notification from this app that names it within 30 seconds (read from the Windows notification history).
  G7 requires an enabled sign-in entry for this app (a packaged startup task, a Run registry value, a Startup folder shortcut, or a scheduled task that runs at logon) and requires that starting the app from that entry works.
  To test the other requirements, don't leave files in the real Downloads folder: add a temporary folder through the app's folder picker and create test files there, or delete anything you create in Downloads.
---

I keep losing track of what I've downloaded. Build me a small Windows app that watches my Downloads folder and shows a Windows notification as soon as a new file lands there, with the file's name in it, so I can open the file or show it in its folder straight from the notification.

It should start automatically when I sign in to Windows, so I never have to remember to open it, and it should keep watching after I close its window.

When I open the app, I want a window listing what arrived (newest first, with name, size, type and when it arrived), where I can open a file, show it in File Explorer, or clear the list. Let me pause notifications for an hour, add other folders to watch, and ignore file types I don't care about, like temporary files and partial downloads.

Make it feel like a native Windows 11 app.
