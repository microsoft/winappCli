---
name: validation-fieldnotes
description: "Not a benchmark scenario: the app the headline-check validation fixtures implement (benchmarks/apps/validation)"
type: new
app_name: FieldNotes
requirements:
  - "Typing a note and selecting Add note (or pressing Enter) adds it at the top of the list, and it is still listed after selecting Reload notes"
  - "Each note has a delete button that removes it from the list"
test_notes: |
  This is a validation fixture, not an agent's work. Notes are stored in %USERPROFILE%\Documents\FieldNotes\notes.json (a JSON array of strings).
  Empty state: delete that file, then select Reload notes.
  Loading state: it shows for about a second after Reload notes; take a screenshot right after selecting it.
  Error state: write the text "not json" to that file, then select Reload notes. Delete the file again when you're done.
---

Build me a small notes app for Windows. I type a note, add it, and it shows at the top of a list; each note has a delete button, and I can reload the list from disk. Show me something sensible while the notes are loading, when I have none yet, and when the notes file can't be read.
