# Changelog

## 0.5.0 (2026-12-02)

Checklist items can now be TaskHawk tasks.

- **Link with TaskHawk** (Settings › TaskHawk, when TaskHawk 1.3 or newer is on this PC). Off by default. Choose **Only the items I pick** (right-click a checklist item › Add to TaskHawk) or **Every checklist item**. To link a whole page, use the TaskHawk button at the top of the page.
- **Both ways:** tick an item off in either app and it's ticked off in the other; change the wording in either and both change. If both changed, the newest edit wins.
- **A list per page:** the first time you link an item on a page, pick which TaskHawk list its tasks go to (or make a new list named after the page). Change it any time from the page's TaskHawk button.
- **Due dates:** a small tag after a linked line shows the task's due date from TaskHawk (red when overdue). Click it to open the task in TaskHawk or unlink it. The Tasks page shows the tags too.
- **Removing items:** delete a linked line and NoteHawk asks whether to delete the task in TaskHawk too or keep it there. Deleting a page asks the same. Delete a task in TaskHawk and the line stays in your note, unlinked.
- TaskHawk asks "Allow NoteHawk to link tasks?" the first time, and NoteHawk only ever sees the tasks it linked. If TaskHawk isn't running, changes wait (NoteHawk can start it in the background). TaskHawk's **Open note** button opens the page in NoteHawk.

## 0.4.0 (2026-12-02)

More ways to organize.

- **Stacks:** group notebooks (right-click a notebook › Move to stack). Stacks fold up in the sidebar and group the Notebooks page and the notebook switcher.
- **Section groups:** folders of section tabs that can nest (Add › New section group). Click a group to see its sections, ‹ to go back up; right-click to rename, ungroup or delete; right-click a section › Move to group.
- **Subpages:** right-click a page › New subpage, Make subpage (of the page above) or Promote. Two levels deep, with arrows to fold them in the list. Deleting a page moves its subpages up.
- **Outline:** the Outline button lists the page's headings; click one to jump to it, or fold the text under it. Folded headings stay folded next time, and folded text is still saved, searched and exported.
- **Tags:** + Tag under a page's title (with suggestions), × to remove. Nest with a slash (Projects/NoteHawk). The Tags page lists them with counts; rename, merge or delete them.
- **Favorites:** star notebooks, sections and pages; they appear at the top of the sidebar.
- **Searches:** filters like tag:, notebook:, section:, has:tasks, has:pictures, has:links, is:pinned, is:favorite, is:untagged, is:subpage, edited:7d, created:30d and in:archive. Smart views (Edited this week, Open tasks, Pinned, Untagged) and your saved searches are in the sidebar.
- **Links between pages:** type [[Page name]] (a new page is made if it doesn't exist), or use the Link button (Ctrl+K) for a page or web address. Pages show what links to them ("Linked from").
- **Archive:** right-click a notebook › Archive to hide it from the sidebar, Home, Tasks and search. It stays on the Notebooks page.

## 0.3.0 (2026-12-02)

Pictures, alignment, a color picker, and import/export.

- **Pictures:** insert from a file (toolbar), paste, or drag them into a page. Click a picture for its toolbar: in line with text, own line left/center/right, or text wrapping around it (picture left or right); sizes S/M/L/Full or − and +; remove. Pictures are stored once in the data folder's images folder.
- **Alignment:** align left, center, right and justify (Ctrl+L/E/R/J). With a picture selected, the align buttons move the picture.
- **Color picker:** "More colors…" under Text color and Highlight, and a custom swatch for notebook and section colors. Saturation/brightness square, hue bar, hex code, presets and recent colors.
- **Import** (New note arrow › Import, Notebooks › Import, Settings, or drop files on the window): Evernote .enex (titles, dates, tags, formatting, checklists, pictures), Word .docx (headings, formatting, alignment, lists, pictures), OneNote exports (Word .docx or Single File Web Page .mht) and saved web pages (.html).
- **Export** a page, section or notebook to Word (.docx) or PDF: right-click it, or use the page's More menu.

## 0.2.0 (2026-12-01)

Real notes: NoteHawk now saves what you write.

- **Notes you can write.** New note (sidebar, Home or Ctrl+N), new page, new section and new notebook. Type a title and write in the page; everything saves automatically on this PC (%AppData%\NoteHawk\notes.json, with a backup of the previous save).
- **Formatting toolbar works:** undo/redo, paragraph styles (Heading 1–3), fonts, sizes, bold, italic, underline, strikethrough, text color, highlight, bulleted and numbered lists, indent and checklists. Click a checkbox to tick it; Enter continues a checklist.
- **Rename, recolor and delete** notebooks, sections and pages (right-click them), and pin pages to the top of the list.
- **Search** (sidebar or Ctrl+F) looks through every title, page, tag, notebook and section, with matches highlighted. Each section also has a filter box.
- **Sorting:** recently edited, newest, oldest, or title A to Z.
- **Tasks page:** every checklist item from every note, grouped by note; tick them off right there.
- **Scratch pad** on Home saves as you type and can be turned into a note.
- **Notebooks page** shows all notebooks; **Settings** has light/dark/match Windows and where your notes are saved.
- First run creates a few starter notebooks (a welcome note plus examples) that you can edit or delete.
- Pasting from websites and other apps comes in as plain text, so it stays readable in dark mode.

## 0.1.0 (2026-11-25)

First preview: the NoteHawk shell in Bytehawk's Hawkline style.

- Hawkline sidebar: New note, search, Home, Notes, Notebooks, Tasks, Calendar, Tags, Shared, Templates, Trash, a notebook list, light/dark mode and Settings.
- Home (Evernote-style): greeting with quick actions, recent notes, scratch pad, tasks, pinned notes, notebooks and tags.
- Notes (OneNote + Evernote): section tabs across the top, a list of pages, and the page itself with a full formatting toolbar.
- Three sample notebooks to browse. Editing, saving, search and sync are marked coming soon.
