# File Storage & Sync — Architecture Plan

Status: **superseded by [aether-plan.md](aether-plan.md) on 2026-12-20** · Last updated: 2026-08-02

Plan for how Aether stores user-created documents (text, csv, json, md, and a future
rich block format), how they're organised into folders, and how they might eventually
sync to a user's machine.

---

## Goal

Users create folders and documents inside Aether, edit them in the app's own editor, and
save over the stored copy. Later, documents can contain images and diagrams, and
optionally mirror to a folder on the user's computer.

---

## Current state

| File | What exists |
| --- | --- |
| `Aether/Models/Folder.cs` | `Id`, `ParentId` (self-FK), `UserId`, `Name`, `CreatedAt` — already the right shape |
| `Aether/Models/File.cs` | `Id`, `FolderId`, `Path`, `FileName`, timestamps — needs rework |
| `Aether/Models/User.cs` | `Id`, `Username`, `Role`, `CreatedAt` |
| `Aether/Data/DbContext.cs` | `AppDbContext` with `Folders`, `Files`, `Users` |
| `Aether/Services/FileService.cs` | `GetFileById` done, `CreateFile` unimplemented |

Single project (`Aether.csproj`), Blazor Server, SQL Server via `IDbContextFactory`.

---

## Decisions

### 1. Folders are virtual — they exist only in the database

Blob storage has no folders. It's a flat key/value store where `/` in a key is a display
convention the portal renders as a tree; you cannot create an empty folder because there's
nothing to create.

Encoding paths into blob keys makes every structural operation expensive: renaming a folder
means copy+delete of every blob beneath it (there is no rename API), and moving a file
between folders is likewise a copy+delete.

**Therefore:** the tree lives in `folders`, blobs get opaque keys (`{userId}/{assetGuid}`).
Folder rename = one UPDATE. File move = one UPDATE of `folder_id`.

### 2. Document content lives in the database; binaries live in blob storage

Text-ish content (txt, csv, json, md, and the future block format) goes in an
`nvarchar(max)` column:

- **Atomicity** — content and metadata save in one transaction. Two systems can disagree;
  one can't. No orphaned blobs, no `updated_at` that lies.
- **Search** — "find recipes mentioning cinnamon" is a query, not a fetch-every-object loop
  or a separate search index that goes stale.
- **Concurrency** — EF Core optimistic concurrency works out of the box (see decision 4).
  Against blobs it's hand-rolled ETag preconditions.
- **Size is a non-issue** — a large markdown doc is ~100KB. Ten thousand is ~1GB.

Binaries (images, diagrams, PDFs) are the opposite on every point — large, never searched
internally, and better served to the browser directly than streamed through the app. Those
go to blob storage, with only the key in the database.

### 3. The rich document format is a block model, not a file format

The "custom file maker" doesn't need a language or a parser. It's an ordered list of typed
blocks, serialised as JSON into the same `content` column:

```json
{ "blocks": [
    { "type": "heading",   "text": "Apple Pie" },
    { "type": "paragraph", "text": "Preheat to 375°F." },
    { "type": "image",     "assetId": "8f2c…", "caption": "Lattice top" }
]}
```

Rendering is a loop over blocks with a switch on `type`, one Blazor component per block
type. New block type = new component, no parser changes.

This is structured application data, which is another argument for the database: as a
`.json` blob you couldn't query it, index it, or partially update it, and every save would
be a full read-modify-write with no concurrency control.

Image blocks store an **asset id**, never a URL — see decision 5.

### 4. Every document carries a `rowversion` concurrency token

SQL Server bumps `rowversion` automatically on every update. EF Core (`[Timestamp]`)
includes it in the UPDATE's WHERE clause, so a stale write affects zero rows and throws
`DbUpdateConcurrencyException`.

Without it, two tabs open on the same document means the second save silently destroys the
first with no error and no trace. It's cheap now and painful to retrofit once there's data.
It also becomes the sync cursor in phase 5.

### 5. Store storage *keys*, never URLs

URLs change — storage account moves, a CDN goes in front, public blobs become time-limited
SAS tokens, dev differs from prod. A URL persisted across thousands of rows makes each of
those a data migration; a key makes them a config change.

The same applies inside block JSON. An `assetId` is a stable indirection: the document says
"image #8f2c", the `assets` table says where that currently lives. It also enables
per-request authorisation (verify ownership, then hand back a short-lived SAS URL) and
orphan cleanup (scan documents for referenced ids, delete unreferenced blobs).

### 6. Business logic moves to a class library; hosting stays a deployment detail

A standalone API app now would force a bad choice for the Blazor app: call the API over
HTTP (a network hop added to every page render, for a component that already runs in-process
next to the database), or hit the database directly (two codebases enforcing the same
invariants, drifting apart on the first one-sided bugfix).

Splitting services is for independent scaling and deploy cadence. We have one user base and
one deploy.

**Therefore:** four projects, two deployables.

---

## Target project structure

```
Aether.Core        class library — models, AppDbContext, services, business rules
Aether.Contracts   class library — DTOs only; no EF, no dependencies
Aether.Web         Blazor Server — UI + /api/* endpoints; references Core + Contracts
Aether.Desktop     (phase 5) tray/worker app; references Contracts only
```

`Aether.Web` renders pages by calling `Core` in-process, and serves the same operations to
the desktop client over `/api/*` through the identical service methods — one implementation
of every rule.

`Aether.Contracts` keeps EF entities off the wire, so a column rename isn't a breaking
change for installed desktop clients.

If a standalone `Aether.Api` is ever genuinely needed, it references `Core` and takes the
endpoint registrations — an afternoon's work, because the logic was never in the host.

---

## Target schema

### `folders` — unchanged from today

```
id                int          PK
user_id           int          FK → users.id
parent_id         int?         FK → folders.id, null = root
name              nvarchar(255)
created_at        datetime2
```

Unique on `(user_id, parent_id, name)`. Enforce a max nesting depth in code.

### `documents` — reworked from `files`

```
id                int          PK
user_id           int          FK → users.id
folder_id         int          FK → folders.id
name              nvarchar(255)
content_type      nvarchar(50)     'text' | 'markdown' | 'csv' | 'json' | 'aether-doc'
content           nvarchar(max)
created_at        datetime2
updated_at        datetime2
row_version       rowversion       [Timestamp]
```

Changes from the current `File`: `path` is dropped (content lives here now), `filename`
becomes `name`, and `content_type` / `content` / `row_version` are added.

### `assets` — new

```
id                uniqueidentifier PK      GUID, doubles as the storage key
user_id           int          FK → users.id
document_id       int?         FK → documents.id
storage_key       nvarchar(400)            {userId}/{id}
mime_type         nvarchar(100)
size_bytes        bigint
original_filename nvarchar(255)
created_at        datetime2
```

GUID rather than int specifically so blob paths aren't enumerable from a single leaked URL.

---

## Roadmap

### Phase 0 — Restructure (do first)

Mechanical while the codebase is ~5 files; a real refactor once twenty components
`@inject` concrete types.

- [ ] Create `Aether.Core`, move `Models/`, `Data/`, `Services/`
- [ ] Create `Aether.Contracts`
- [ ] Rename `Aether` → `Aether.Web`, add project references
- [ ] Rename model `File` → `Document` (kills the `System.IO.File` collision already being
      worked around by the `using File = Aether.Models.File;` alias in `FileService.cs`
      and `DbContext.cs`)
- [ ] Fix the `usernname` typo in `Models/User.cs` (and the column, if it's typo'd in the DB too)

### Phase 1 — Folders and text documents

The actual product. Everything after this is additive.

- [ ] Migration for the `documents` table
- [ ] `FolderService`: create, rename, move, delete (cascade rules), list tree
- [ ] `DocumentService`: create, load, save, rename, move, delete
- [ ] Folder tree component with create/rename/delete
- [ ] Plain-text editor with save; handle `DbUpdateConcurrencyException` with a
      "modified elsewhere" prompt
- [ ] Markdown editor with preview
- [ ] Full-text search across a user's documents

### Phase 2 — Binary assets

- [ ] Choose provider (Azure Blob assumed); Azurite for local dev
- [ ] `assets` table + migration
- [ ] `IAssetStorage` abstraction so provider choice isn't load-bearing
- [ ] Upload endpoint (plain HTTP, **not** through SignalR interop)
- [ ] Download endpoint with ownership check → short-lived SAS URL
- [ ] Orphan cleanup job

### Phase 3 — Block editor (`aether-doc`)

- [ ] Block schema + versioning field for future format migrations
- [ ] Renderer: `foreach` block → component per type
- [ ] Blocks: heading, paragraph, image, table, list
- [ ] Editing UI: add / reorder / delete blocks
- [ ] Export to markdown

### Phase 4 — Browser-based local mirror (optional; skippable if going straight to phase 5)

One-way only: the database is the source of truth and the local folder is a mirror we
overwrite. The browser cannot observe local file changes — the File System Access API
grants write access, not observation — so two-way sync is not possible here.

- [ ] JS module wrapping `showDirectoryPicker()` / `getFileHandle()` / `createWritable()`
- [ ] Persist the directory handle in IndexedDB; re-request permission on return (needs a
      user gesture)
- [ ] Start interop from `OnAfterRenderAsync(firstRender)` — JS is unavailable during
      prerender
- [ ] Write the DB copy to disk on every save
- [ ] Hash before overwriting; warn on "changed outside Aether"
- [ ] Fall back to plain downloads on Firefox/Safari (picker APIs are Chromium-only —
      **verify current support before building**)

### Phase 5 — Desktop app and two-way sync

The most expensive item on this list by a wide margin, and worth little until the web app
is genuinely useful. A native process *can* observe local changes via `FileSystemWatcher`,
which is what makes real two-way sync possible.

- [ ] Token auth for non-browser clients — OAuth device flow or PKCE, tokens in DPAPI /
      credential manager, refresh handling. Usually the largest single chunk of this phase.
- [ ] Change feed: `GET /api/changes?since={cursor}` keyed on `row_version`
- [ ] Soft deletes + tombstones — a vanished row can't be synced as a deletion
- [ ] Tombstone retention policy
- [ ] `Aether.Desktop`: `FileSystemWatcher`, local state db, sync loop
- [ ] Conflict handling: keep both, rename the loser
      `ApplePie (conflict from DAVID-LAPTOP).md`. Do not auto-merge.

---

## Open questions

- **Blob provider** — Azure Blob assumed for the plan; not committed. The `IAssetStorage`
  abstraction in phase 2 keeps this cheap to change.
- **Auth** — `users` table exists but no auth flow yet. Needs deciding before phase 5, and
  probably before phase 1 ships to anyone real.
- **Document size cap** — worth setting a limit before users find it the hard way.
- **Sharing** — everything above is single-owner. Shared folders would change the
  authorisation model significantly; deliberately out of scope for now.
- **Versioning / history** — a `document_versions` table is easy to add given content is in
  the database. Not scheduled.
