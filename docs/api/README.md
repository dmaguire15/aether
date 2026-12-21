# Aether API (v1): a guide for the app

Everything the website can do with a vault, the API can do too: folders, notes, uploaded
files, search, tags, the graph and the trash. It sits under `/api/v1` on the same server as
the website, uses JSON, and calls the same rules the website does.

- **The contract:** [`openapi.json`](openapi.json) (OpenAPI 3.1) describes every endpoint,
  request and response. Generate the Swift networking code from it, for example with
  Apple's [swift-openapi-generator](https://github.com/apple/swift-openapi-generator).
- **This page** explains what the document can't: how signing in works, how saving and
  conflicts work, how uploads work, and the limits.

The app can be months older than the server, so `/api/v1` only ever grows: new endpoints
and new fields, never renamed or removed ones. Ignore fields you don't know.

The examples use `https://aether.example.com` and placeholder credentials.

## Signing in

The app signs in once with the email and password and gets two tokens. Store them in the
Keychain; never store the password.

```sh
curl -X POST https://aether.example.com/api/v1/auth/login \
  -H "Content-Type: application/json" \
  -d '{"email": "you@example.com", "password": "your-long-password"}'
```

```json
{
  "tokenType": "Bearer",
  "accessToken": "CfDJ8…",
  "expiresIn": 3600,
  "refreshToken": "CfDJ8…"
}
```

Send the **access token** with every other request:

```sh
curl https://aether.example.com/api/v1/tree \
  -H "Authorization: Bearer CfDJ8…"
```

The access token works for an hour (`expiresIn` is in seconds). When it runs out, requests
get `401`. Swap the **refresh token** for a new pair and retry the request once:

```sh
curl -X POST https://aether.example.com/api/v1/auth/refresh \
  -H "Content-Type: application/json" \
  -d '{"refreshToken": "CfDJ8…"}'
```

The answer has the same shape as the login answer. Keep both new tokens. A refresh token
works for 30 days, so an app that is opened at least once a month never asks for the
password again.

If the refresh itself gets `401`, show the sign-in screen. That happens when the refresh
token has expired, the account was deleted, or **the password was changed** (changing the
password cuts off every refresh token issued before it).

Things to know:

- A wrong email, a wrong password and a locked account all get the same `401` and the same
  message, on purpose. After 5 wrong passwords the account is locked for 5 minutes.
- `/auth/login` and `/auth/refresh` together are limited to 20 requests a minute from one
  network address; past that the answer is `429` with a `Retry-After` header (seconds).
- There is no sign-out endpoint. Tokens aren't stored on the server, so signing out means
  deleting them from the Keychain. An access token taken from a device keeps working until
  it expires (at most an hour); to cut off every device at once, change the password.
- Sign-up isn't part of the API. Accounts are made on the website, when sign-up is open.
- `GET /api/v1/me` returns `{ "id", "email" }` for whoever the token belongs to.

## Errors

Every error answer has the same body, with a message written to be shown to the user as is:

```json
{ "error": "There is already a note named “Shopping” here." }
```

| Status | Meaning |
| --- | --- |
| `400` | A rule was broken (the message says which), or the request couldn't be read: not JSON, a required field missing or `null`, a number sent as a string. |
| `401` | Not signed in, or the token has expired or is wrong. Refresh, then sign in again. |
| `404` | It doesn't exist, it's in the trash, or it isn't yours: the same answer for all three. |
| `409` | A save lost a race with another device. See [Saving a note](#saving-a-note). |
| `413` | The request is too large. |
| `415` | Wrong `Content-Type` (send `application/json`, or `multipart/form-data` for uploads). |
| `429` | Too many sign-in attempts from this address. Wait `Retry-After` seconds. |
| `500` | Something went wrong on the server. Try again later. |

The upload endpoint's answers carry `error` too, alongside their list of files.

## Shapes

- **Ids.** Folders and notes have number ids; files have GUIDs.
- **`null` means the top level.** A folder's `parentId`, a note's or file's `folderId`.
- **Fields.** A field the OpenAPI document marks as required is always present; one marked
  nullable may be `null`. Request fields follow the same rule: leave optional ones out.
- **Times** are UTC, to the second, with a `Z`: `"2026-12-20T10:15:30Z"`. Swift's
  `JSONDecoder` reads them with `.dateDecodingStrategy = .iso8601`.
- **`rowVersion`** is a short base64 string (`"AAAAAAAAB9E="`). Treat it as opaque: keep it,
  send it back unchanged, never decode or compare it.
- **Enums** are lower-case words: the trash's `kind` is `"folder"`, `"note"` or `"file"`.

## Browsing

`GET /api/v1/tree` returns every live folder, note and file, without note text:

```json
{
  "folders": [{ "id": 3, "parentId": null, "name": "Recipes" }],
  "notes":   [{ "id": 12, "folderId": 3, "title": "Soup" }],
  "files":   [{ "id": "0f8fad5b-…", "folderId": 3, "name": "soup.jpg", "mimeType": "image/jpeg", "sizeBytes": 48213 }]
}
```

Build the tree from `parentId` and `folderId`. Open a note with `GET /api/v1/notes/{id}`,
which adds `content`, `rowVersion`, `createdAt` and `updatedAt`.

## Creating, renaming, moving, trashing

| | Create | Rename and/or move | To the trash |
| --- | --- | --- | --- |
| Folder | `POST /folders` `{ name?, parentId? }` | `PATCH /folders/{id}` | `DELETE /folders/{id}` (with everything in it) |
| Note | `POST /notes` `{ title?, folderId?, content? }` | `PATCH /notes/{id}` | `DELETE /notes/{id}` |
| File | `POST /files` (see [Uploads](#uploads)) | `PATCH /files/{id}` | `DELETE /files/{id}` |

- Create answers `201` with the new item. Send `{}` for a "New folder" or an "Untitled" note
  at the top level.
- `PATCH` takes a new name (`name`, or `title` for notes), a move, or both, and answers `200`
  with the item as it is now:

  ```json
  { "title": "Soup (winter)" }
  { "move": { "folderId": 7 } }
  { "move": {} }
  { "name": "Desserts", "move": { "folderId": 7 } }
  ```

  `move` is an object of its own so that "move to the top level" (`"move": {}`, or a
  `folderId` of `null`) is different from "don't move" (no `move` at all). A `400` means
  nothing changed.
- `DELETE` answers `204`. Names must be valid Windows file names and unique (ignoring case)
  within their folder; breaking that is a `400` with a message.

## Saving a note

Saving replaces the note's whole text, and only if the note hasn't changed since the version
your edit started from:

```sh
curl -X PUT https://aether.example.com/api/v1/notes/12 \
  -H "Authorization: Bearer CfDJ8…" -H "Content-Type: application/json" \
  -d '{"content": "Leeks, potatoes, stock.", "rowVersion": "AAAAAAAAB9E="}'
```

- **`200`** `{ "id", "rowVersion", "updatedAt" }`: saved. Use the new `rowVersion` for the
  next save.
- **`409`**: the note changed somewhere else first. Nothing was saved. The body carries the
  note as it is now, so you need no second request:

  ```json
  {
    "error": "This note was changed somewhere else after you started editing.",
    "current": { "id": 12, "folderId": 3, "title": "Soup", "content": "…", "rowVersion": "AAAAAAAAB9U=", "createdAt": "…", "updatedAt": "…" }
  }
  ```

  Then, as the website does:
  1. If `current.content` is the text your edit **started from**, only the title or folder
     changed (a rename or a move also changes `rowVersion`). Save again straight away with
     `current.rowVersion`; don't bother the user.
  2. Otherwise someone else changed the text. Ask: **keep mine** (save again with
     `current.rowVersion`) or **take theirs** (show `current.content`, and keep
     `current.rowVersion`).

  If the server already holds exactly the text you are saving (a retry after a dropped
  connection, say), the answer is `200`, not `409`.
- **`404`**: the note is in the trash or gone. Keep the user's text somewhere (as a new
  note, for example).
- **`400`**: the text is over 500,000 characters, or the `rowVersion` isn't one this server
  sent.

## Uploads

`POST /api/v1/files` takes `multipart/form-data`: one or more parts named `file`, and
optionally a field `folderId` (leave it out for the top level).

```sh
curl -X POST https://aether.example.com/api/v1/files \
  -H "Authorization: Bearer CfDJ8…" \
  -F "file=@IMG_0042.jpg" -F "file=@receipt.pdf" --form-string "folderId=3"
```

Each file succeeds or fails on its own:

```json
{
  "created": [{ "id": "0f8fad5b-…", "folderId": 3, "name": "IMG_0042.jpg", "mimeType": "image/jpeg", "sizeBytes": 2483021 }],
  "failed":  [{ "name": "receipt.pdf", "error": "There isn't room for this file: you've used 1 GB of your 1 GB." }]
}
```

- `201` when at least one file was stored; `400` when none was (then `error` repeats the
  first failure's message, or says what was wrong with the request).
- A name that is taken gets a number before the extension: `IMG_0042 2.jpg`.
- The file's type comes from its extension, never from the request's `Content-Type`.
- Limits: 25 MB a file, 10 files a request, 1 GB per account (trashed files count until
  they are purged). `GET /api/v1/files/usage` returns `{ usedBytes, quotaBytes, maxFileBytes }`
  so the app can refuse a file before sending it.

Download with `GET /api/v1/files/{id}`. It supports `Range` requests (for video and large
PDFs) and `If-None-Match` (a file's `ETag` never changes, because its bytes never do). Add
`?download=1` to ask for a download rather than display; the app can ignore it.
`GET /api/v1/files` lists every file, like the tree's `files`.

## Search, tags, links, graph

- `GET /api/v1/search?q=apple pie&limit=50`: notes containing every word, in the title or
  the text, ignoring case; title matches first. Each hit has `noteId`, `folderId`, `title`
  and a `snippet` of text around the first match (empty when only the title matched).
  `limit` is 1 to 200.
- `GET /api/v1/tags`: `[{ "tag": "project/alpha", "count": 3 }]`. Tags are lower case,
  without `#`.
- `GET /api/v1/tags/project`: the notes tagged `#project` or anything under it
  (`#project/alpha`). Nested tags go in the path as they are: `/api/v1/tags/project/alpha`.
- `GET /api/v1/notes/{id}/backlinks`: the notes whose text has a `[[link]]` to this one.
- `GET /api/v1/graph`: `{ nodes: [{ id, title, folderId }], edges: [{ sourceId, targetId }] }`.

## Trash

- `GET /api/v1/trash`: what is in the trash, newest first. A trashed folder is one line and
  stands for everything that went in with it. Folders and notes have `id`; files have
  `fileId`.
- `POST /api/v1/trash/restore` with `{ "kind": "note", "id": 12 }`,
  `{ "kind": "folder", "id": 3 }` or `{ "kind": "file", "fileId": "0f8fad5b-…" }`: `204`.
  It goes back where it was (or to the top level if that folder is gone), as
  "Name (restored)" if its name was taken meanwhile. Fetch the tree afterwards.

## Limits at a glance

| What | Limit |
| --- | --- |
| Note text | 500,000 characters |
| A JSON request | about 3 MB (`413` beyond) |
| One uploaded file | 25 MB |
| Files per upload request | 10 |
| Storage per account | 1 GB |
| Sign-in and refresh | 20 a minute per network address (`429`) |
| Wrong passwords | 5, then the account is locked for 5 minutes |
| Access token | 1 hour |
| Refresh token | 30 days |
| Search results | 200 |

## The website, for completeness

The website's own pages can call these endpoints too (its uploads do), signed in by its login
cookie instead of a bearer token. Because a browser sends that cookie with every request,
even ones another site's page starts, any change made with the cookie must also carry the
page's anti-forgery token (header
`RequestVerificationToken`, or the `__RequestVerificationToken` form field). A request
signed in only by a bearer token needs no such token; the app never deals with this.

## Keeping openapi.json up to date

`openapi.json` is saved from the running app. After changing an endpoint, run the app in
Development and save `/openapi/v1.json` over it (the document is served only in
Development). A test (`ApiShapeTests`) fails while the saved copy is out of date.
