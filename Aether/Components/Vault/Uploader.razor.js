// The browser half of Uploader.razor: sending files to the server.
//
// Files go to POST /api/v1/files as an ordinary HTTP upload, not over Blazor's
// live connection. That connection is built for small messages (a click, a
// key, a bit of text); a 20 MB photo pushed through it would hold up every
// other message of the tab until it was through. A plain upload also lets the
// browser report how far it has got, for the progress bar.
//
// Three ways in, all handled here because each needs the browser:
//   - a button or menu item with a data-upload-folder attribute opens the file
//     picker (it must open during the click itself; browsers refuse to open
//     it later, after a round trip to the server);
//   - files dropped from the desktop onto the folder tree;
//   - sendFiles(), which NoteEditor.razor.js calls for images pasted or
//     dropped into a note.

// Set by init(): the upload address, the anti-forgery token, the limits and
// the message for a file that is too big. One Uploader per tab, so one set.
let settings = null;

// Uploads run one after another: a second drop while the first is still
// sending waits its turn, so the progress bar only ever shows one at a time.
let queue = Promise.resolve();

// Called once by Uploader.razor after its first render. input is its hidden
// <input type="file">; dotNetRef is the component, for reporting back.
// Returns an object with dispose(), which removes everything set up here.
export function init(input, dotNetRef, options) {
    settings = options;

    // A click on anything marked data-upload-folder ("" = the top level, else
    // a folder id) opens the file picker for that folder. The listener is on
    // the whole document, so buttons Blazor adds later (a folder's menu) work
    // without setting anything up for them.
    function onClick(event) {
        const button = event.target instanceof Element ? event.target.closest("[data-upload-folder]") : null;
        if (!button || !input) {
            return;
        }
        input.dataset.folder = button.dataset.uploadFolder ?? "";
        // Emptied so that choosing the same file twice in a row still counts
        // as a change.
        input.value = "";
        input.click();
    }

    function onChange() {
        const files = Array.from(input.files ?? []);
        input.value = "";
        enqueue(files, input.dataset.folder ?? "", dotNetRef);
    }

    // ----- Dropping files from the desktop -----
    //
    // Only drags that carry files are handled here. Dragging a row of the tree
    // to move it carries text instead, and is left entirely to Blazor's own
    // handlers in Sidebar.razor, so the two never get in each other's way.
    //
    // The place a drop goes: inside a folder (the <li> of a folder row, which
    // also holds everything shown inside that folder) uploads there; anywhere
    // else on the tree, to the top level. Elsewhere on the page the drop is
    // refused, so that the browser doesn't open the file in place of the app.

    let highlighted = null;        // the folder <li>, or the tree, now marked
    let leaveTimer = null;

    function placeOf(event) {
        const target = event.target instanceof Element ? event.target : null;
        const tree = target?.closest("[data-upload-drop]");
        if (!tree) {
            return null;
        }
        const folder = target.closest("[data-folder-id]");
        return folder && tree.contains(folder)
            ? { element: folder, folderId: folder.dataset.folderId, className: "file-drop" }
            : { element: tree, folderId: "", className: "file-drop-top" };
    }

    // The classes are added here, not by Blazor, so the highlight follows the
    // pointer with no trip to the server. Neither element has a class that
    // Blazor rewrites: the <li> has none, and the tree's is fixed text.
    function highlight(place) {
        const element = place?.element ?? null;
        if (highlighted && highlighted !== element) {
            highlighted.classList.remove("file-drop", "file-drop-top");
        }
        highlighted = element;
        element?.classList.add(place.className);
    }

    function onDragOver(event) {
        if (!carriesFiles(event)) {
            return;
        }
        clearTimeout(leaveTimer);
        const place = placeOf(event);
        highlight(place);

        // The note editor handles drops of its own (it uploads and inserts
        // the image); it has said so by calling preventDefault already.
        if (event.defaultPrevented) {
            return;
        }
        // Calling preventDefault on dragover is what allows a drop at all.
        // Off the tree the drop is still "allowed", but as "none": the pointer
        // shows it can't be dropped, and the browser won't open the file.
        event.preventDefault();
        event.dataTransfer.dropEffect = place ? "copy" : "none";
    }

    // dragleave fires every time the pointer crosses from one element to
    // another, not only when it leaves the tree. dragover keeps firing while
    // the pointer is over the page, so the highlight is only removed if no
    // dragover follows shortly: the pointer has left the window, or the drag
    // was cancelled.
    function onDragLeave(event) {
        if (!carriesFiles(event)) {
            return;
        }
        clearTimeout(leaveTimer);
        leaveTimer = setTimeout(() => highlight(null), 150);
    }

    function onDrop(event) {
        if (!carriesFiles(event)) {
            return;
        }
        clearTimeout(leaveTimer);
        highlight(null);
        if (event.defaultPrevented) {
            return;
        }
        event.preventDefault();

        const place = placeOf(event);
        if (place) {
            enqueue(Array.from(event.dataTransfer.files), place.folderId, dotNetRef);
        }
    }

    document.addEventListener("click", onClick);
    input?.addEventListener("change", onChange);
    document.addEventListener("dragover", onDragOver);
    document.addEventListener("dragleave", onDragLeave);
    document.addEventListener("drop", onDrop);

    return {
        dispose() {
            document.removeEventListener("click", onClick);
            input?.removeEventListener("change", onChange);
            document.removeEventListener("dragover", onDragOver);
            document.removeEventListener("dragleave", onDragLeave);
            document.removeEventListener("drop", onDrop);
            clearTimeout(leaveTimer);
            highlight(null);
        },
    };
}

// Whether a drag carries files from outside the browser (or the clipboard).
export function carriesFiles(event) {
    return Array.from(event.dataTransfer?.types ?? []).includes("Files");
}

// Queues an upload from the picker or a drop, reporting to the Uploader
// component as it goes: started, progress, each batch stored, finished.
function enqueue(files, folder, dotNetRef) {
    if (files.length === 0) {
        return;
    }
    const folderId = folder === "" ? null : Number(folder);

    // .catch: the component may have gone (the tab is closing). Nothing to do.
    const call = (method, ...args) => dotNetRef.invokeMethodAsync(method, ...args).catch(() => {});

    queue = queue.then(async () => {
        await call("UploadStarted", files.length);

        // Progress is sent at most every 200 ms: each report is a message to
        // the server, and the browser reports many times a second.
        let lastSent = 0;
        let lastPercent = -1;
        const onProgress = (sent, total) => {
            const percent = total > 0 ? Math.floor((sent / total) * 100) : 100;
            const now = Date.now();
            if (percent !== lastPercent && (now - lastSent >= 200 || percent === 100)) {
                lastSent = now;
                lastPercent = percent;
                call("UploadProgress", percent);
            }
        };
        const onBatch = (batch) => {
            if (batch.created.length > 0) {
                return call("BatchUploaded", folderId);
            }
        };

        const result = await sendFiles(files, folderId, onProgress, onBatch);
        await call("UploadFinished", result.created.length, result.failed);
    }).catch(() => {});
}

// Sends files to a folder (folderId null = the top level) and returns
// { created: [FileSummary...], failed: [{ name, error }...] }. Never throws:
// every way an upload can go wrong ends up as a message in failed.
//
// onProgress(sentBytes, totalBytes) reports how far it has got; onBatch is
// called with each batch's own result as soon as it is stored.
export async function sendFiles(files, folderId, onProgress, onBatch) {
    const created = [];
    const failed = [];
    if (!settings) {
        // Uploader.razor hasn't started yet. Shouldn't happen: it is part of
        // the sidebar, which is on every page that can upload.
        return { created, failed: files.map((file) => ({ name: file.name, error: "Uploads aren't ready yet. Try again in a moment." })) };
    }

    // Checked here first so that the message comes at once rather than after
    // sending 25 MB for nothing. The server checks again, and its answer is
    // the one that counts.
    const toSend = [];
    for (const file of files) {
        if (file.size > settings.maxFileBytes) {
            failed.push({ name: file.name, error: settings.tooLargeMessage });
        } else {
            toSend.push(file);
        }
    }

    const total = toSend.reduce((sum, file) => sum + file.size, 0);
    let finished = 0; // bytes of the batches already sent

    // The server takes at most maxFilesPerRequest files per request.
    for (let start = 0; start < toSend.length; start += settings.maxFilesPerRequest) {
        const batch = toSend.slice(start, start + settings.maxFilesPerRequest);
        const batchBytes = batch.reduce((sum, file) => sum + file.size, 0);

        const result = await sendBatch(batch, folderId, (fraction) =>
            onProgress?.(finished + fraction * batchBytes, total));

        created.push(...result.created);
        failed.push(...result.failed);
        finished += batchBytes;
        onProgress?.(finished, total);
        await onBatch?.(result);
    }

    return { created, failed };
}

// One request. Resolves with { created, failed } whatever happens.
//
// XMLHttpRequest rather than fetch(): fetch can't report how much of an
// upload has been sent, and that is what the progress bar shows.
function sendBatch(batch, folderId, onProgress) {
    return new Promise((resolve) => {
        const everyFile = (error) => ({ created: [], failed: batch.map((file) => ({ name: file.name, error })) });

        const form = new FormData();
        for (const file of batch) {
            form.append("file", file, file.name);
        }
        if (folderId !== null && folderId !== undefined) {
            form.append("folderId", String(folderId));
        }

        const request = new XMLHttpRequest();
        request.open("POST", settings.url);

        // The anti-forgery token. The browser sends the login cookie with any
        // request to our site, even one started by another site's page; the
        // token, which only our own pages have, is how the server knows this
        // one came from us. Without it the server refuses the upload.
        request.setRequestHeader("RequestVerificationToken", settings.token ?? "");

        // Parsed for us; null when the answer isn't JSON.
        request.responseType = "json";

        // The size of the request body, not just the files (the form adds a
        // little), so it is turned into a fraction of the whole.
        request.upload.onprogress = (event) => {
            if (event.lengthComputable && event.total > 0) {
                onProgress(event.loaded / event.total);
            }
        };

        request.onload = () => {
            const body = request.response;
            if ((request.status === 201 || request.status === 400) && Array.isArray(body?.created)) {
                // A 400 about the request as a whole ("send at most 10 files",
                // "that folder doesn't exist any more") names no file in
                // failed; it applies to all of them.
                let failed = Array.isArray(body.failed) ? body.failed : [];
                if (failed.length === 0 && body.error) {
                    failed = everyFile(body.error).failed;
                }
                resolve({ created: body.created, failed });
            } else if (request.status === 401) {
                resolve(everyFile("You're signed out. Sign in again, then try once more."));
            } else if (request.status === 400) {
                // A 400 that isn't the endpoint's own answer: the anti-forgery
                // check refused it, usually because the page is out of date.
                resolve(everyFile("The upload was refused. Reload the page and try again."));
            } else if (request.status === 413) {
                resolve(everyFile(settings.tooLargeMessage));
            } else {
                resolve(everyFile("The server couldn't store this file. Try again later."));
            }
        };
        request.onerror = () => resolve(everyFile("The upload didn't reach the server. Check your connection and try again."));
        request.send(form);
    });
}
