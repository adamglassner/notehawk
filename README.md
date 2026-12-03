<p align="center"><img src="assets/notehawk-256.png" width="128" alt="NoteHawk icon"></p>

# NoteHawk

A free notes app for Windows from **Bytehawk Studio**, part of the Hawk suite. It works like Evernote and OneNote together: notebooks with OneNote-style section tabs and pages, an Evernote-style note list and Home dashboard, tags, tasks and search. It uses Bytehawk's Hawkline look (the same left sidebar as Guardrail EHS and WillowWallet).

> **Version 0.6.0:** notebooks (in stacks), section groups, sections and pages with subpages; pictures, checklists you can link to TaskHawk tasks, links between pages, an outline with folding, tags, favorites, saved searches and an archive. Templates, a calendar with daily journal pages, meeting notes and reminders, the Trash and page history. Sync between your PCs and shared notebooks through your own [NoteHawk Server](server/README.md), end-to-end encrypted. Import from Evernote, OneNote and Word; export to Word and PDF. Tables, ink and more are still **coming soon**.

## Run it

- **Installer:** `NoteHawk-<version>-Setup.exe` from Releases (or through the Bytehawk Studio Launcher).
- **From source:** install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), then double-click `run.bat`.
- **Build the exe, zip and installer:** `.\build.ps1` (needs Inno Setup 6: `winget install JRSoftware.InnoSetup`).

## Planned

- Rich text editor: styles, fonts, lists, checklists, tables, images, attachments, code blocks, ink and audio
- Notebooks → sections → pages, section groups, notebook stacks
- Search, including text in images and PDFs
- Web clipper
- PIN/password lock with encrypted notes
- Comments on shared pages
- Import from Evernote (.enex) and OneNote

## Project layout

| Path | What |
|---|---|
| `src/NoteHawk.Desktop` | WPF (.NET 8) app |
| `src/NoteHawk.Desktop/Models/ModuleCatalog.cs` | every sidebar section and its planned features |
| `src/NoteHawk.Desktop/Services/NoteStore.cs` | notebooks, sections and notes, saved to `%AppData%\NoteHawk\notes.json` |
| `src/NoteHawk.Desktop/Views/NoteEditor.cs` | the page editor (rich text, toolbar, checklists, autosave) |
| `src/NoteHawk.Desktop/Models/StarterContent.cs` | the notebooks created on first run |
| `src/NoteHawk.Desktop/Services/ImageStore.cs` | pictures in pages and their layouts |
| `src/NoteHawk.Desktop/Services/Importer.cs`, `HtmlToFlow.cs` | Evernote, Word, OneNote and web-page import |
| `src/NoteHawk.Desktop/Services/Exporter.cs` | Word and PDF export |
| `src/NoteHawk.Desktop/Services/SyncService.cs` | sync and shared notebooks (with `server/NoteHawk.Sync`) |
| `src/NoteHawk.Desktop/Services/TemplateStore.cs`, `CalendarData.cs`, `PageHistory.cs` | templates, calendar and reminders, page history |
| `server/` | NoteHawk Server: sync and sharing server, web panel, Docker, installer ([README](server/README.md), [protocol](server/PROTOCOL.md)) |
| `tools/make_icon.py` | draws the app icon |
| `tools/make_icon_font.py` | builds the icon font from Fluent UI System Icons (MIT) |
| `installer/NoteHawk.iss` | Inno Setup installer |

Releasing: bump `<Version>` in the .csproj and push to `main`; CI builds, self-tests (against a real NoteHawk Server), test-installs and publishes the GitHub Release. NoteHawk Server releases as `server-v<version>` when `server/NoteHawk.Server/NoteHawk.Server.csproj` changes.

© 2026 Bytehawk Studio. MIT License.
