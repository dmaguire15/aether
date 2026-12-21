# Aether — Product & Architecture Plan

Status: draft · Last updated: 2026-12-20 · Supersedes [file-storage-plan.md](file-storage-plan.md)

## What Aether is

A cloud-based notes vault, in the spirit of Obsidian: folders, markdown notes, and
uploaded files (photos, PDFs, anything else), all stored on a server and reachable from
three places:

1. **The website**, in any browser.
2. **An iPhone app**, native Swift.
3. **A downloadable Windows app**, first as a window onto the cloud, later with a real
   folder of `.md` files on disk that stays in sync.

All three show the same vault. Change something on one and it's there on the others.

## Decisions made on 2026-12-20

| Question | Decision |
| --- | --- |
| Offline support | **Online-only first.** One copy of the data lives on the server and every client reads and writes it directly, so there is nothing to sync yet. Offline comes last. |
| iPhone app | **Native Swift (SwiftUI)**, talking to the server over an HTTP API. Not MAUI Blazor Hybrid. |
| Desktop app | **Window now, real folder later.** The server is designed from day one so that folder sync can be added without reworking it. |
| First-version note features | Live markdown editor, search and tags, graph view. Wiki links are included too, because a graph has nothing to draw without them. |
| Database schema | **EF Core migrations**, replacing the hand-built database. The schema lives in the repo and can be recreated anywhere. |
| Audience | **Just David for now, other people later.** Every row has an owner from the start; sign-up stays closed until it is opened deliberately. |
| Layout | **Sidebar folder tree with the note beside it**, like Obsidian. A zoomable home dashboard is a later idea (see Ideas). |
| Desktop platform | **Windows first, Mac possibly later.** The plan keeps the Mac door open (see phases 7 and 9). |
| Upload limits | **25 MB per file, 1 GB per user.** Decided 2026-12-20; one setting each, easy to raise. |

## The shape of the system

```
                      ┌────────────────────────────────────┐
  Browser ──────────► │  Aether web app (ASP.NET Core)     │
  (Blazor pages)      │                                    │
                      │   Blazor pages ──┐                 │
  iPhone app ───────► │                  ├─► Services ─────┼──► SQL database
  (Swift, /api/v1)    │   /api/v1/* ─────┘   (all rules)   │    (folders, notes, file metadata)
                      │                                    │
  Windows app ──────► │                                    ├──► File storage
  (window, later sync)│                                    │    (photos, PDFs, other uploads)
                      └────────────────────────────────────┘
```

The one rule that makes three clients affordable: **every rule lives in a service class,
and both the Blazor pages and the API endpoints call the same service methods.** A page
never talks to the database directly, and neither does an endpoint. Then "create a note"
behaves identically whether it came from the browser, the phone, or the desktop app.

The Swift app shares no code with the server. It shares the *API*, so the API is the
contract and has to stay backward compatible: a phone can be running a three-month-old
build of the app.

## Data model

Carried over from the old plan because the reasoning still holds:

- **Folders exist only in the database.** Renaming or moving a folder is one row update.
- **Note text lives in the database**, in a text column. That makes search a query, and a
  save one transaction.
- **Uploaded files live in file storage** (Azure Blob in production). The database holds
  only their metadata and an opaque storage key, never a URL.
- **Every row carries a `row_version`.** SQL Server changes it on every update. A save
  sends back the version it loaded; if the row has changed since, the save is rejected
  instead of silently overwriting the other device's edit.

New in this plan:

- **Deletes are soft.** Rows get a `deleted_at` timestamp instead of being removed. This
  gives you a Trash with restore now, and it is what folder sync needs later: a sync
  client cannot learn about a deletion from a row that no longer exists.
- **Notes are plain markdown.** The custom block-document format from the old plan is
  dropped. CSV, JSON and other text files are ordinary uploads.

### Tables

```
folders      id, user_id, parent_id?, name,
             created_at, updated_at, deleted_at?, row_version

notes        id, user_id, folder_id?, title, content (markdown),
             created_at, updated_at, deleted_at?, row_version

files        id (GUID), user_id, folder_id?, name, mime_type, size_bytes, storage_key,
             created_at, updated_at, deleted_at?, row_version

note_tags    note_id, tag                         rebuilt from the note text on every save
note_links   source_note_id, target_title,        rebuilt from the note text on every save
             target_note_id?                      (null = link to a note that doesn't exist yet)

users        managed by ASP.NET Core Identity (replaces the hand-built table)
```

A null `folder_id` or `parent_id` means "at the top level of the vault". Names are unique
within a folder, ignoring trashed rows. `files.id` is a GUID because it doubles as the
storage key, and a GUID can't be guessed from a neighbouring one.

In C#, the `File` class is renamed (`StoredFile`) so it stops colliding with
`System.IO.File`.

## Roadmap

Each phase ends with something you can use. Phases 3 and 4 can swap if uploads matter
to you sooner than search and graph.

### Phase 0 — Clean slate

Done 2026-12-20.

- [x] Fix the build: remove the empty `CreateFile` stub in `FileService.cs`
- [x] Update the EF Core / SQL Server packages to clear the `System.Security.Cryptography.Pkcs` warning
- [x] Switch to EF Core migrations. The first migration creates the account tables,
      `folders` and `notes`; the other tables arrive with the phases that use them. The
      app now uses a new database, `aether_dev`. The hand-built `aether` database is
      untouched and can be dropped whenever you like
- [x] Replace `File` with `Note` (adds `content`, drops `path`)
- [x] Add ASP.NET Core Identity: sign in, sign out, and sign-up behind a switch
      (`Registration:Open` in configuration: on for local development, off by default)
- [x] Remove the hardcoded user id `1`. Pages get the signed-in user from `CurrentUser`
      and pass the id to the services, and every query filters by it
- [x] A small test project (`Aether.Tests`) with one kind of test: user A cannot read
      user B's data. It runs against a throwaway database on the local SQL Server

Login comes this early because phase 2 puts the app on the public internet.

Left for later: nothing yet signs a user out of an already-open page when their password
changes or their account is removed (the login cookie is rechecked, an open live
connection is not). It matters once there are other users.

### Phase 1 — Folders and notes (web)

Built and browser-tested 2026-12-20.

- [x] Folders: create, rename, move, nest, send to trash
- [x] Notes: create, rename, move, send to trash
- [x] Layout: folder tree in a sidebar, note in the main pane; on phone widths it becomes a
      drill-down list
- [x] Editor: CodeMirror 6 (the editor Obsidian uses) with markdown highlighting. It is
      loaded from one pre-built file; `editor-bundle/` holds what is needed to rebuild it
- [x] Rendered view using Markdig, as a side-by-side or toggle preview. Raw HTML and
      `javascript:` links in a note are neutralised
- [x] Autosave a moment after typing stops; "changed on another device" prompt when the
      `row_version` check fails
- [x] Trash view with restore

Rules added along the way: names must be valid Windows file names (so every note can
become a real file in phase 9), names are unique within a folder ignoring case, and a
note is capped at 500,000 characters.

Small things found in testing, all fixed the same day:

- [x] Row menus near the bottom of a long tree now open upward, and ignore clicks for the
      first quarter second, so a double-click on "⋯" can no longer hit "Move to trash"
- [x] Links to other sites in the preview open in a new tab
- [x] After a rename the row goes straight to the new name
- [x] Favicon added
- [x] Leaving a note with an unresolved "changed elsewhere" prompt keeps your text as a
      separate note, "Title (my version)"
- [x] Drag and drop in the sidebar: folders and notes into, out of and between folders
      (mouse only; touch screens use "Move to…"). Not yet tried in Firefox

### Phase 2 — Put it online

**Milestone: the same Aether on your PC and your iPhone, in the browser.**

- [ ] Deploy to Azure App Service with Azure SQL
- [ ] Secrets and connection strings in Azure configuration, not in the repo
- [ ] Create your account on the live site: turn `Registration:Open` on in Azure
      configuration, sign up, turn it off again straight away
- [ ] Check what database backups the chosen tier gives you
- [x] Add a web app manifest and icons, so the site can be installed as an app from
      Edge/Chrome on the PC and added to the iPhone home screen. Done 2026-12-20; no service
      worker is needed for this today

The step-by-step guide for everything else in this phase is [deploy-azure.md](deploy-azure.md).

From here on you are using it daily, which is the best guide to what phase comes next.

### Phase 3 — Search, tags, links, graph

Done 2026-12-20, on branch `update/phase-3-search-links`.

- [x] Search across note titles and text. Uses a simple `LIKE` query; move to SQL
      Server full-text search when it gets slow
- [x] `#tags`: parsed on save, tag list in the sidebar, a page per tag (`/tag/...`).
      Nested tags (`#project/aether`) are supported
- [x] `[[Wiki links]]`: parsed on save, clickable in the rendered view, autocomplete in the
      editor. Clicking a link to a note that doesn't exist yet creates it
- [x] Backlinks panel ("Linked from") under each note
- [x] Graph view at `/graph`: notes as dots, links as lines, drawn with the `force-graph`
      JavaScript library

Known gaps, not yet scheduled:

- Renaming a note doesn't rewrite the `[[links]]` that point at it; they become links to a
  missing note
- A note whose title contains `#` can't be linked to
- The graph takes a few seconds to settle on screen

### Phase 4 — Files

Done 2026-12-20, on branch `update/phase-4-files`.

- [x] `IFileStorage` with two implementations: a local folder for development, Azure Blob
      for production. Which one the live site uses is still to be decided
      ([deploy-azure.md](deploy-azure.md), Stage 2.5)
- [x] Upload endpoint (plain HTTP, which the Swift app will reuse), capped at 25 MB a file
      and 10 files a request
- [x] Download endpoint that checks ownership before serving. Types that could run as a
      page (HTML, SVG) are always sent as downloads
- [x] Photos shown inline, PDFs in the browser's viewer, audio and video in the browser's
      player, everything else as a download
- [x] Embed images in notes with `![[photo.jpg]]`. Pasting or dropping an image into the
      editor uploads it and inserts the embed
- [x] Storage quota per user (1 GB), shown at the bottom of the sidebar
- [x] Files live in the sidebar tree like notes: drag, rename, move, trash, restore
- [x] Open tabs keep each other up to date (the first half of phase 8, done early)

Known gaps, not yet scheduled:

- Files in the trash still count toward the quota, and nothing empties the trash. A
  "delete forever" is needed before anyone can hit the limit (see phase 9's retention item)
- Not yet tried on a real phone; phone browsers may not show PDFs inside the page, so the
  file page also offers "Open in a new tab"
- A note and a file in one folder may share a name; left for phase 9, where it matters

### Phase 5 — The public API

Some endpoints exist by now for file uploads. This phase completes and hardens them.

Done 2026-12-20, on branch `update/phase-5-api`. The guide for whoever writes an app against
it is [api/README.md](api/README.md); the machine-readable description is
[api/openapi.json](api/openapi.json).

- [x] `/api/v1/*` endpoints for everything the web app can do, calling the same services
- [x] Token login for apps (Identity's built-in bearer and refresh tokens). Browsers keep cookies
- [x] Saves carry `rowVersion`; a conflict returns HTTP 409 with the server's current note
- [x] Generated OpenAPI document, so the Swift app's networking code can be generated from it

To settle before the API is on the public internet:

- An access token keeps working for up to an hour after a password change; there is no
  "sign out everywhere" yet
- Five wrong passwords lock the account for five minutes, on the website too, so someone
  who knows the email could keep its owner locked out
- Azure must keep the app's data-protection keys across restarts, or every app is signed
  out on each deployment
- The sign-in rate limit is per client address; check the app sees real addresses behind
  Azure's front end

```
POST   /api/v1/auth/login · /refresh
GET    /api/v1/tree                      folders, plus note and file metadata
POST   /api/v1/folders        PATCH · DELETE /api/v1/folders/{id}
POST   /api/v1/notes          GET · PUT · DELETE /api/v1/notes/{id}
POST   /api/v1/files          GET /api/v1/files/{id}           the file itself
GET    /api/v1/search?q=
```

### Phase 6 — iPhone app (Swift)

Lives in an `ios/` folder in this repo, so an API change and the app change that needs it
land together.

- [ ] Sign in; tokens stored in the Keychain
- [ ] Browse folders, open notes, rendered markdown view
- [ ] Edit notes: native text editor on markdown source, with the same conflict prompt
- [ ] Search and tags
- [ ] Upload photos from the camera and library; view photos and PDFs
- [ ] Share-sheet extension: "Save to Aether" from other apps
- [ ] Apple Developer account ($99/yr) for TestFlight. Without it, a build installed from
      your Mac stops working after 7 days

The app deliberately trails the website: a feature proves itself on the web first, then
gets built in Swift. Graph view on the phone waits until last.

### Phase 7 — Windows app, as a window

- [ ] Small .NET desktop app hosting the live site in a WebView2 window
- [ ] Taskbar and tray icon, starts where you left off, global shortcut for a quick note
- [ ] Installer and an update path

It loads the real website, so it never falls behind. It is a .NET process rather than an
installed web page because phase 9 needs somewhere to run the folder sync.

**Mac later:** the window itself is Windows-only code, but it is small. On a Mac the
cheapest route is to extend the Swift iPhone app to run on macOS, since SwiftUI apps can
target both. Until then, the site can be installed as an app from Safari or Chrome.

### Phase 8 — Live updates

- [x] Open browser tabs hear about changes made in other tabs or through the API, and
      update without a refresh (done in phase 4, through `VaultEvents`). An open editor
      keeps its own text; the conflict banner covers a note changed elsewhere
- [ ] The same for the phone and desktop apps: the server pushes "something changed" to
      them over SignalR, so an edit on the PC appears on the phone without a refresh
- [ ] Until then: refresh on focus in the browser, pull-to-refresh on the phone

### Phase 9 — Offline and the real folder

The most expensive phase by a wide margin. Everything before it works without it.

- [ ] Change feed: `GET /api/v1/changes?since={cursor}`, driven by `row_version`, including
      trashed rows
- [ ] Windows app: pick a folder, write the vault into it as `.md` files and uploads, watch it
      for changes, sync both ways
- [ ] Keep the sync logic in its own .NET library with no Windows-specific code. .NET and
      its file watcher run on macOS too, so a Mac version then needs only a new shell
- [ ] Conflicts keep both copies: `Apple Pie (conflict from DAVID-PC).md`. No auto-merge
- [ ] iPhone app: local cache for offline reading, then offline edits queued for upload
- [ ] Trash retention policy (how long before trashed rows are really deleted)

## Risks worth knowing now

- **Blazor Server on a phone browser.** The page holds a live connection to the server, and
  iOS Safari drops it when the tab goes to the background, so you will see "reconnecting"
  on return. This affects only the phase 2 stopgap, and it is one reason the native app is
  worth building.
- **Building every feature twice.** That is the real price of the Swift app. The trailing
  rule in phase 6 keeps it bounded.
- **The free Azure tier** sleeps when idle and caps live connections at about five. Fine for
  one person. The move to a paid tier or Container Apps is already pencilled in.
- **Things to verify before relying on them:** full-text search availability on your SQL
  Server Express install; current install requirements for web apps on iOS.

## Ideas beyond Obsidian (unscheduled)

None of these are in the roadmap yet. They are candidates to slot in once phase 2 is live
and daily use shows what is missing. Each one leans on something a cloud vault has and a
folder of local files does not: a server, a database, and a phone app.

| Idea | What it is | Cost |
| --- | --- | --- |
| **Tasks view** | Every `- [ ]` checkbox across all notes, collected into one list with optional due dates. Ticking one updates the note. Brings back the original task-manager idea without a separate system. | Medium |
| **Version history** | Keep earlier versions of each note and restore any of them. Cheap because note text is already in the database. | Small |
| **Search inside uploads** | Read the text out of PDFs and photos (OCR) so search finds a receipt or a scanned page, not just notes. | Medium |
| **Quick capture** | Get a thought in without opening the app: iPhone share sheet and widget, a global shortcut on the PC, an email address that turns mail into notes. | Small each |
| **Scan to Aether** | Use the iPhone camera's document scanner to save paper as a PDF in a folder. | Small (iOS has it built in) |
| **Daily note and calendar** | One note per day, opened from a calendar. Notes and tasks with dates show up on it. | Medium |
| **Home dashboard** | A landing screen with pinned notes, recent edits and tasks due. | Small |
| **Zoomable folder map** | A home screen that shows folders as a map you zoom into and out of, as an alternative to the sidebar. Requested 2026-12-20; to be added later. | Large |
| **Share by link** | A read-only public link to one note or file. | Small, but needs care on access rules |
| **Web clipper** | Save a web page as a markdown note from the browser or share sheet. | Medium |
| **Ask your vault** | Ask a question in plain language and get an answer drawn from your notes, with links to the sources. Also summaries and suggested tags. | Medium, plus a per-use AI cost |
| **Templates** | New notes from a saved skeleton (meeting, recipe, project). | Small |
| **Reminders** | A date on a note or task sends a notification to the phone. | Medium |

Suggested first three, once notes are in daily use: **version history** (small, and a
safety net for everything else), **tasks view** (makes it a dashboard rather than only a
notebook), and **quick capture** on the phone.

## Open questions

1. **Which ideas to schedule, and where.** Decide after phase 2.

## Concepts you'll meet, in C# terms

| Concept | First appears | What it is |
| --- | --- | --- |
| ASP.NET Core Identity | Phase 0 | The framework's user system: password hashing, login cookies, tokens. Its login pages render as plain HTML rather than over the live connection, because a cookie can only be set in a normal HTTP response. |
| `AuthorizeView` / `[Authorize]` | Phase 0 | How a component or page says "signed-in users only". The attribute works as it does on an MVC controller. |
| JS interop | Phase 1 | Calling JavaScript from C# and back (`IJSRuntime`). The editor is a JavaScript library, so the page hands it the text and receives changes through interop. Typing stays in the browser; only saves cross to the server. |
| Minimal APIs | Phase 4 | `app.MapGet("/api/v1/...", handler)` in `Program.cs`. Controllers without the controller classes, with services injected as handler parameters. |
| SignalR | Phase 8 | The live connection Blazor Server already uses for the UI. In phase 8 you use it directly to push your own messages. |
