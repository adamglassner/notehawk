# Changelog

## 0.8.0 (2026-12-05)

Everything that was still "coming soon": drawings, audio recordings, search inside pictures and PDFs, a web clipper and comments.

- **Drawings:** the pen button adds a drawing sheet to the page. Draw or write by hand with five pen colors, a highlighter and an eraser; undo, clear, and drag the bottom edge to make it taller. Drawings sync with the page and come out as pictures when you print or export to Word and PDF.
- **Audio recordings:** the microphone button records into the page (with a timer, Stop and Cancel). Recordings play right in the page with a seek bar, are shrunk to .m4a where Windows can, and sync like attached files. Right-click one to save a copy.
- **Search inside pictures and PDFs:** NoteHawk reads the words in your pictures and in attached PDFs with Windows' own text recognition, in the background, and search finds them ("Found in a picture or PDF"). What it reads stays on this PC; pages in password-protected sections aren't read.
- **Web clipper:** Home › **Clip web page**, the New note menu, or **Ctrl+Shift+W**. Paste an address (it's filled in if you just copied one) and keep the **Article** (no menus, ads or comments), the **Full page**, or a **Bookmark** with the title, summary and main picture. Pictures come along, links still work, and each clip starts with a link back to the page and gets the "web clip" tag.
- **Comments:** select words and click the comment button (or **Ctrl+Alt+M**, or right-click › Comment on this) to comment on them, or comment on the whole page. Reply, resolve and reopen, edit or delete your own; click a comment's quote to jump to those words. Pages with open comments show a count in the page list. In shared notebooks everyone sees comments, and people who can only view can comment too (needs NoteHawk Server 1.2.0).
- Links in imported web pages (and clips) are real links you can click, and imported text is no longer justified.
- Removed the last "coming soon" buttons and placeholder pages.

## 0.7.0 (2026-12-03)

Tables, code, equations and attachments; find and replace, spell check and printing; password-protected sections; your own page style, backups and keyboard shortcuts.

- **Tables:** the table button in the toolbar inserts one of any size. Add or delete rows and columns, make the first row a header, widen or even out columns (right-click a cell or use the table button). Tab moves to the next cell and adds a row at the end.
- **Attached files:** attach any file (up to 100 MB) with the paper clip, or drag it onto a page. It shows as a card: **Open**, **Save a copy** or remove it. Attachments sync with the page through NoteHawk Server, encrypted (the server now accepts files up to 110 MB).
- **Code blocks** for a dozen languages (C#, JavaScript, Python, SQL and more) with colors, a language picker and **Copy**; Enter on an empty last line leaves the block. **Inline code** with Ctrl+`.
- **Equations:** type math like `x^2 + \frac{1}{2}` or `sqrt(a^2 + b^2)` with Greek letters and symbols; click an equation to edit it. Equations are searchable.
- **Find and replace** in a page (Ctrl+H), with match case and Replace all.
- **Spell check** with red squiggles; right-click a word for suggestions, **Ignore** or **Add to dictionary**.
- **Print** a page (Ctrl+P), a section, a notebook or selected pages, with a preview and "Page N of M" at the bottom.
- **Password-protected sections**, like OneNote: right-click a section tab › **Password protect this section**. Its pages are encrypted (AES-256) on this PC, in backups and on your NoteHawk Server, and are hidden, even from search, until you type the password. Open sections lock again after a few minutes without use, when you switch to another app (if you choose), or with **Ctrl+Alt+L**. Change or remove the password from the same menu.
- **Page style** (Settings): font, size, line spacing, page width and plain, lined or grid paper, with a preview.
- **Backups:** a backup every day (keeps the newest 7, 14 or 30), **Back up now**, **Restore** (backs up what you have first) and **Export everything** as a .zip. Export or print all your notes from Settings.
- **Keyboard shortcuts:** see them all (Ctrl+/) and change the app's own. Today's journal moved to **Ctrl+Shift+J** (Ctrl+J is Justify).
- Settings has new cards for page style, password-protected sections, backups, keyboard shortcuts and import; the "coming soon" list is gone, and the Welcome page no longer says sync is coming later.

## 0.6.1 (2026-12-03)

Select several pages at once.

- **Select pages:** Ctrl+click pages in the list to pick several, Shift+click to pick a run of them, or Ctrl+A for all. You can also click the **Select** button above the list (or right-click a page › **Select pages…**) and tick pages with plain clicks.
- With pages picked, the bar above the list shows how many and lets you **move them all to the Trash** (or press Delete), **pin**, **star** or **export** them to Word or PDF. Right-click any picked page for the same menu. Esc stops selecting.
- **One Undo** in the message brings every deleted page back, subpages included.

## 0.6.0 (2026-12-02)

Calendar, templates, the Trash, page history, and sync and sharing through NoteHawk Server.

- **Trash:** deleting a page, section or notebook moves it to the Trash (with **Undo** in the message). The Trash page lists everything by when it was deleted, with a preview; **Restore** puts it back where it was (bringing back its notebook or section if those were deleted too), **Delete forever** removes it. Search the Trash, empty it, and choose when it empties itself: after 7, 30 or 90 days, or never.
- **Page history:** while you edit, NoteHawk keeps the page as it was every 10 minutes (up to 60 versions). The history button above a page shows them by day with a preview; restore any of them (the current text is kept as a version, so you can go back).
- **Templates:** a gallery of built-in templates (meeting notes, one-on-one, standup, weekly review, project plan, to-do list, brainstorm, daily journal, recipe, trip planner, lecture notes, book notes) with previews and categories. **New page from a template** in the New note menu or a section's menu. **Save as template** from a page's ··· menu; {date}, {weekday}, {time} and other placeholders fill in when used, and today's date in the title becomes {date}. Give a section a **default template** for its new pages.
- **Calendar:** month, week and day views of your journal pages, meeting notes, reminders, TaskHawk due dates of linked checklist items, and the pages you made each day. **Today's journal** (Ctrl+J) opens or starts the day's journal page; **Meeting notes** starts notes for any day. Put any page on a day from its ··· menu.
- **Reminders:** the bell above a page sets a reminder (later today, this evening, tomorrow morning, next week or any date and time). When it's due, a reminder pops up in the corner with **Open**, **Snooze** and **Done**.
- **Sync & sharing** (Settings › Sync & sharing): connect to your own NoteHawk Server to keep notebooks, pictures, templates, saved searches and the Trash the same on every PC. Everything is encrypted on your PC before it's sent.
- **Shared notebooks:** click **Share** above a page, type someone's username on your server and choose **Can edit** or **Can view**. They get an invitation on their **Shared** page; once they accept, the notebook syncs between you. Change what people can do, remove them, or stop sharing; people can leave a notebook shared with them. View-only notebooks can be read and copied but not changed. Each shared notebook has its own encryption key, so the server can't read it.
- **NoteHawk Server** (new, in Bytehawk Servers): Windows service, Linux/Raspberry Pi or Docker, port 8686, with a web panel for users, invites, shared notebooks, logs and backups.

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
