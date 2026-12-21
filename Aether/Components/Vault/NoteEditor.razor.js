// The browser half of NoteEditor.razor: the CodeMirror editor itself.
//
// A file named after a component with ".js" on the end is a "collocated" module.
// The build serves it at /Components/Vault/NoteEditor.razor.js, and NoteEditor
// loads it with import(), the browser's way of loading a JavaScript module.
//
// The C# side calls create() once, and gets back an object whose methods
// (setText, getText, takePending, setNoteTitles, setFileNames, focus, destroy) it can
// call later. In the other direction we call the component's [JSInvokable]
// methods through dotNetRef.

import { EditorView, EditorState, keymap, placeholder, minimalSetup, indentWithTab,
         markdown, markdownLanguage, syntaxHighlighting, HighlightStyle, tags,
         autocompletion, Decoration, MatchDecorator, ViewPlugin }
    from "/lib/codemirror/codemirror.js";

// The upload half of the sidebar's Uploader, for files pasted or dropped into
// the editor. A relative address, so it is the very same module the Uploader
// loaded, with its settings (the anti-forgery token and the limits).
import { sendFiles, carriesFiles } from "./Uploader.razor.js";

// How long typing has to pause before the text is sent to be saved.
const SAVE_DELAY_MS = 600;

const monospace = "ui-monospace, SFMono-Regular, Consolas, \"Liberation Mono\", monospace";

// Colours and sizes for the markdown as you type it. CodeMirror's markdown parser
// labels each piece of text with a "tag" (heading1, emphasis, url...); this maps
// tags to styles. Colours are the app's CSS variables, so dark mode just works.
const highlightStyle = HighlightStyle.define([
    { tag: tags.heading1, fontSize: "1.6em", fontWeight: "bold" },
    { tag: tags.heading2, fontSize: "1.35em", fontWeight: "bold" },
    { tag: tags.heading3, fontSize: "1.15em", fontWeight: "bold" },
    { tag: tags.heading, fontWeight: "bold" }, // h4 to h6
    { tag: tags.strong, fontWeight: "bold" },
    { tag: tags.emphasis, fontStyle: "italic" },
    { tag: tags.strikethrough, textDecoration: "line-through" },
    { tag: [tags.link, tags.url], color: "var(--accent)" },
    { tag: tags.monospace, fontFamily: monospace, fontSize: "0.9em" },
    { tag: tags.quote, color: "var(--muted)" },
    // The markdown punctuation itself: # * ` > [ ] and so on. Listed last so it
    // stays muted even inside a link or heading.
    { tag: [tags.processingInstruction, tags.meta], color: "var(--muted)" },
]);

// The editor's own look. "&" means the editor's outer element; the other keys
// are CSS selectors for parts of the editor CodeMirror creates. The values are
// the app's design tokens (app.css), so dark mode just works.
//
// The editor isn't a box with its own scrollbar: it is as tall as its text,
// and the sheet around it (.sheet-scroll in editor.css) scrolls title and
// text together. CodeMirror works out which lines are on screen from that
// outer scroller by itself.
//
// Its content element (.cm-content) covers the whole sheet: the side padding,
// the space beside short lines and the empty space below the last line are
// all part of it, so a click anywhere there is a click in the editor, and
// CodeMirror puts the caret in the nearest line (or at the end, below the
// text) by itself. --fill is the height of the sheet below the title, kept up
// to date by create() below; --sheet-pad, the side padding, is the same
// expression the title and the preview use (editor.css), so all three start
// at exactly the same left edge.
const theme = EditorView.theme({
    "&": {
        backgroundColor: "transparent", // the sheet behind supplies the colour
        color: "var(--text)",
        fontSize: "var(--text-body)",
    },
    "&.cm-focused": {
        outline: "none",
    },
    ".cm-scroller": {
        fontFamily: "var(--font-ui)", // the app's own font, not CodeMirror's monospace
        lineHeight: "1.6",
        overflow: "visible",
    },
    ".cm-content": {
        padding: "var(--text-top) var(--sheet-pad) var(--text-end)",
        minHeight: "var(--fill, 0px)",
        // An I-beam everywhere on the sheet, not only over the letters.
        cursor: "text",
    },
    // No indent of its own, so the text lines up with the title above it.
    ".cm-line": {
        padding: "0",
    },
    // A 2 px caret in the accent colour. (It jumps, it doesn't glide.)
    ".cm-cursor, .cm-dropCursor": {
        borderLeft: "2px solid var(--accent)",
        marginLeft: "-1px",
    },
    "&.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground, .cm-selectionBackground, .cm-content ::selection": {
        backgroundColor: "color-mix(in srgb, var(--accent) 30%, transparent)",
    },
    ".cm-placeholder": {
        color: "var(--muted)",
    },
    // [[links]] and #tags in the text (see linkAndTagTint below).
    ".cm-wiki-link, .cm-tag": {
        color: "var(--accent)",
    },
    // The list of note titles that [[ opens (see noteTitleCompletions below):
    // a popover like the app's menus. CodeMirror's own colours are fixed
    // greys and blues; these follow the theme.
    ".cm-tooltip.cm-tooltip-autocomplete": {
        backgroundColor: "var(--raised)",
        color: "var(--text)",
        border: "1px solid var(--border)",
        borderRadius: "var(--radius-md)",
        padding: "var(--space-1)",
        boxShadow: "var(--shadow-pop), inset 0 1px 0 var(--highlight)",
        fontSize: "var(--text-ui)",
        transformOrigin: "top left",
        animation: "cm-pop-in var(--dur-pop-in) var(--ease-out)",
    },
    ".cm-tooltip.cm-tooltip-autocomplete > ul": {
        fontFamily: "var(--font-ui)",
        maxHeight: "16rem",
        maxWidth: "min(24rem, 80vw)",
        scrollbarWidth: "thin",
    },
    ".cm-tooltip.cm-tooltip-autocomplete > ul > li": {
        display: "flex",
        alignItems: "center",
        minHeight: "var(--row-h)",
        padding: "0 var(--space-3)",
        borderRadius: "var(--radius-sm)",
        lineHeight: "1.3",
    },
    ".cm-tooltip.cm-tooltip-autocomplete > ul > li[aria-selected]": {
        backgroundColor: "var(--selected)",
        color: "var(--text)",
    },
    ".cm-completionMatchedText": {
        textDecoration: "none",
        fontWeight: "600",
        color: "var(--accent)",
    },
});

// How far above the bottom of the sheet the line being typed is kept, as a
// share of the sheet's visible height. CodeMirror scrolls the caret into view
// as you type; this margin makes it stop short of the bottom edge, so the
// line you are writing sits about two thirds of the way down, never jammed
// against the edge of the window. The empty space it scrolls into is the
// padding below the text (--text-end in editor.css), which is larger.
const TYPING_MARGIN = 0.3;

const isMac = /Mac|iPhone|iPad|iPod/.test(navigator.platform || navigator.userAgent);

// Draws [[links]] and #tags in the accent colour as you type them, so they
// stand out from the text around them. A MatchDecorator finds every match of a
// regular expression in the lines on screen and marks it with a CSS class; the
// ViewPlugin keeps those marks up to date as the text changes. It only colours
// text, so it can be approximate: the real rules (no tags inside code, say) are
// MarkdownScanner's on the server.
//
// The tag part: a '#' at the start of the line or after a space or bracket,
// then letters, digits, '_', '-' and single '/' between parts, with at least
// one letter somewhere ("#123" is not a tag).
const linkMark = Decoration.mark({ class: "cm-wiki-link" });
const tagMark = Decoration.mark({ class: "cm-tag" });
const linkAndTagMatcher = new MatchDecorator({
    regexp: /\[\[[^\[\]\n]+\]\]|(?<=^|[\s(\[{,;:"'*~|])#(?=[\p{L}\p{N}_\-\/]*\p{L})[\p{L}\p{N}_\-]+(?:\/[\p{L}\p{N}_\-]+)*/gu,
    decoration: (match) => (match[0].startsWith("[[") ? linkMark : tagMark),
});
const linkAndTagTint = ViewPlugin.fromClass(
    class {
        constructor(view) {
            this.decorations = linkAndTagMatcher.createDeco(view);
        }
        update(update) {
            this.decorations = linkAndTagMatcher.updateDeco(update, this.decorations);
        }
    },
    { decorations: (plugin) => plugin.decorations },
);

// Handles two kinds of click in the preview that the browser and Blazor can't
// handle by themselves. Every other link is left alone: links to other notes
// (/note/12) and to tags (/tag/todo) are ordinary addresses inside the app,
// which Blazor follows itself without reloading the page.
//
// 1. A [[link]] to a note that doesn't exist yet. MarkdownRenderer draws it as
//    a <span class="wiki-link missing" data-target="Title">, not a link, since
//    there is nowhere to go. Clicking it asks the C# side (dotNetRef) to create
//    that note and open it. It has role="button" and tabindex="0", so the
//    keyboard can reach it too: Enter or Space does the same as a click.
//
// 2. Links that start with "#". There are two kinds: a jump to a heading in
//    the same note ("#tasks"; MarkdownRenderer gives every heading an id), and
//    a link MarkdownRenderer made harmless by changing its address to "#". The
//    page has <base href="/">, so the browser reads "#tasks" as "/#tasks", and
//    Blazor would leave the note for the home page. Instead we scroll the
//    preview to the heading ourselves, or do nothing for a bare "#".
//
// root is the element holding the sheets (.note-body), not the preview itself:
// the preview is drawn in a different place in Preview and in Split, and is
// taken away in Edit, but root stays for as long as the note is open. A click
// anywhere in it reaches root ("bubbles up"), and the listener checks whether
// it came from inside a preview. That is called event delegation.
export function handlePreviewLinks(root, dotNetRef) {
    // The note was closed while the editor was still starting, so the page
    // element is already gone. Nothing to do, and not worth an error.
    if (!root) {
        return;
    }

    function createLinkedNote(missing) {
        // .catch: the component may be gone already (see sendNow below).
        dotNetRef.invokeMethodAsync("CreateLinkedNoteAsync", missing.dataset.target ?? missing.textContent)
            .catch(() => {});
    }

    root.addEventListener("keydown", (event) => {
        if (event.key !== "Enter" && event.key !== " ") {
            return;
        }
        const missing = event.target.closest(".preview-pane .wiki-link.missing");
        if (missing) {
            // Space would otherwise scroll the preview, as it does on a page.
            event.preventDefault();
            createLinkedNote(missing);
        }
    });

    root.addEventListener("click", (event) => {
        const preview = event.target.closest(".preview-pane");
        if (!preview) {
            return;
        }

        const missing = event.target.closest(".wiki-link.missing");
        if (missing) {
            createLinkedNote(missing);
            return;
        }

        const link = event.target.closest("a");
        const href = link?.getAttribute("href");
        if (!href || !href.startsWith("#")) {
            return;
        }

        // Stops the browser following the link. Blazor checks for this too, and
        // then leaves the click alone.
        event.preventDefault();

        if (href.length > 1) {
            // CSS.escape: the id comes from the note's text, so it may contain
            // characters that mean something in a CSS selector.
            const target = preview.querySelector("#" + CSS.escape(href.slice(1)));
            target?.scrollIntoView();
        }
    });
}

// The view menu has just opened (NoteEditor.razor). Puts the focus on the
// view that is checked, so Enter, Escape and the arrow keys work at once, and
// lets the arrow keys, Home and End move between the choices, as in any menu.
// Blazor makes a new menu element each time it opens, so this runs each time.
export function openMenu(menu) {
    if (!menu) {
        return;
    }

    // The choices that are showing. (On a phone Split is hidden by the CSS;
    // a hidden element has no offsetParent.)
    const items = () => Array.from(menu.querySelectorAll("[role^='menuitem']"))
        .filter((item) => item.offsetParent !== null);

    const checked = items().find((item) => item.getAttribute("aria-checked") === "true");
    (checked ?? items()[0])?.focus({ preventScroll: true });

    menu.addEventListener("keydown", (event) => {
        const list = items();
        const index = list.indexOf(document.activeElement);
        let next = null;
        if (event.key === "ArrowDown") {
            next = list[(index + 1) % list.length];
        } else if (event.key === "ArrowUp") {
            next = list[(index - 1 + list.length) % list.length];
        } else if (event.key === "Home") {
            next = list[0];
        } else if (event.key === "End") {
            next = list[list.length - 1];
        }
        if (next) {
            event.preventDefault(); // the arrow keys would scroll the page too
            next.focus();
        }
    });
}

// Builds the editor inside element, showing text. dotNetRef is the NoteEditor
// component, for calling back into C#.
export function create(element, dotNetRef, text) {
    // Same as handlePreviewLinks: the note was closed while starting.
    if (!element) {
        return null;
    }

    // Why wait for a pause: sending the whole note on every keystroke would mean
    // a database write per key. Instead each keystroke restarts this timer, and
    // only when it runs out (typing has paused) is the text sent once.
    let timer = null;

    // True when there are changes that haven't been sent to C# yet.
    let dirty = false;

    // True only while setText is replacing the document (see setText).
    let settingText = false;

    // The titles of the other notes in the vault, for completing [[links]],
    // and the names of its files, for completing ![[embeds]]. The C# side
    // sends them with setNoteTitles and setFileNames, and again whenever the
    // vault changes.
    let noteTitles = [];
    let fileNames = [];

    // What may be typed inside the brackets: in a [[link]], '|' starts a label
    // and '#' a heading; in an ![[embed]] only '|' ends the name, because '#'
    // is fine in a file name ("Invoice #3.pdf"). A bracket always ends it.
    const linkRule = { names: () => noteTitles, typed: /^[^\[\]|#]*$/, rest: /^[^\[\]|#]*/, end: /^(\]\]|\||#)/ };
    const embedRule = { names: () => fileNames, typed: /^[^\[\]|]*$/, rest: /^[^\[\]|]*/, end: /^(\]\]|\|)/ };

    // Offers note titles while a [[link]] is being typed, and file names while
    // an ![[embed]] is. CodeMirror calls this after each keystroke; returning
    // null means "nothing to offer", and no list opens. So it returns null
    // unless the cursor is inside a "[[" that hasn't been closed yet, on the
    // same line.
    function linkCompletions(context) {
        const line = context.state.doc.lineAt(context.pos);
        const before = line.text.slice(0, context.pos - line.from);
        const open = before.lastIndexOf("[[");
        if (open < 0) {
            return null;
        }
        const rule = before[open - 1] === "!" ? embedRule : linkRule;

        // What has been typed of the name so far. Something the rule doesn't
        // allow means the brackets were closed, or a label or heading has begun.
        const typed = before.slice(open + 2);
        if (!rule.typed.test(typed)) {
            return null;
        }

        // The cursor may be in the middle of a link that already exists
        // ("[[Me|eting]]"). Then the rest of the old name is replaced too, and
        // no second "]]" is added.
        const after = line.text.slice(context.pos - line.from);
        const restOfName = rule.rest.exec(after)[0];
        const closed = rule.end.test(after.slice(restOfName.length));

        return {
            from: line.from + open + 2,
            to: context.pos + restOfName.length,
            // CodeMirror filters these by what has been typed, and highlights
            // the matching letters. apply is what goes into the text.
            options: rule.names().map((name) => ({ label: name, apply: closed ? name : name + "]]" })),
            // While the typing still looks like this, the same list is filtered
            // further instead of asking this function again.
            validFor: rule.typed,
        };
    }

    // ----- Files pasted or dropped into the editor -----
    //
    // An image pasted (a screenshot, say) or a file dropped from the desktop is
    // uploaded to the note's folder, and an ![[embed]] of it goes where it was
    // pasted or dropped. Left to itself, CodeMirror would paste nothing for an
    // image, and would put a dropped file's bytes into the note as if they
    // were text.

    // Where embeds are waiting to go, while their files upload. The user can
    // go on typing meanwhile, which moves the text around; onUpdate moves
    // these positions along with it.
    const waitingEmbeds = new Set();

    // Set by destroy(): the note was closed, so nothing more goes into it.
    let destroyed = false;

    async function uploadAndEmbed(files, pos) {
        const spot = { pos };
        waitingEmbeds.add(spot);
        try {
            // The C# side shows "Uploading…" and says which folder the note is in.
            const folderId = await dotNetRef.invokeMethodAsync("StartUpload", files.length);

            let lastPercent = -1;
            let lastSent = 0;
            const result = await sendFiles(files, folderId, (sent, total) => {
                const percent = total > 0 ? Math.floor((sent / total) * 100) : 100;
                if (percent !== lastPercent && Date.now() - lastSent >= 200) {
                    lastPercent = percent;
                    lastSent = Date.now();
                    dotNetRef.invokeMethodAsync("UploadProgress", percent).catch(() => {});
                }
            });

            if (result.created.length > 0 && !destroyed) {
                // The names the server gave them, which may differ from the
                // names they had ("image 2.png" if "image.png" was taken).
                const text = result.created.map((file) => "![[" + file.name + "]]").join("\n");
                // Move the cursor past the embed only if it hasn't moved on
                // since the paste; otherwise leave it where the user is typing.
                const cursor = view.state.selection.main;
                const followCursor = cursor.empty && cursor.head === spot.pos;
                view.dispatch({
                    changes: { from: spot.pos, insert: text },
                    selection: followCursor ? { anchor: spot.pos + text.length } : undefined,
                    userEvent: "input.paste",
                });
            }

            // Reloads the vault, so the preview can show the embed and the tree
            // lists the file, and reports any file the server refused.
            await dotNetRef.invokeMethodAsync("FinishUpload", result.created.length, result.failed);
        } catch {
            // The component is gone (the note was closed during the upload).
        } finally {
            waitingEmbeds.delete(spot);
        }
    }

    // CodeMirror's hooks for browser events. Returning true means "handled",
    // and CodeMirror then leaves the event alone; false lets it carry on as usual.
    const fileHandlers = EditorView.domEventHandlers({
        paste(event, view) {
            const files = Array.from(event.clipboardData?.files ?? []);
            // Text copied from a word processor can come with a picture of
            // itself as well; the text is what was meant. So files are only
            // uploaded when there is no text to paste.
            if (files.length === 0 || event.clipboardData.getData("text/plain")) {
                return false;
            }
            event.preventDefault();
            uploadAndEmbed(files, view.state.selection.main.head);
            return true;
        },
        // Allowing the drop (preventDefault on dragover) and showing "copy".
        dragover(event) {
            if (!carriesFiles(event)) {
                return false;
            }
            event.preventDefault();
            event.dataTransfer.dropEffect = "copy";
            return true;
        },
        drop(event, view) {
            if (!carriesFiles(event)) {
                return false;
            }
            event.preventDefault();
            const files = Array.from(event.dataTransfer.files);
            if (files.length > 0) {
                // The place in the text under the pointer, or the cursor if
                // the drop was beside the text.
                const pos = view.posAtCoords({ x: event.clientX, y: event.clientY }) ?? view.state.selection.main.head;
                uploadAndEmbed(files, pos);
            }
            return true;
        },
    });

    function clearTimer() {
        clearTimeout(timer);
        timer = null;
    }

    function sendNow() {
        clearTimer();
        dirty = false;
        // .catch: the C# component may already be gone (the user opened another
        // note), and then the call fails. Nothing to do about that here.
        dotNetRef.invokeMethodAsync("OnEditorChanged", view.state.doc.toString()).catch(() => {});
    }

    // Called by CodeMirror after every change to the editor: typing, selection
    // moves, focus changes...
    function onUpdate(update) {
        // Whether the caret last moved because of typing (see typingMargin).
        if (update.transactions.some((tr) => tr.isUserEvent("select.pointer"))) {
            typing = false;
        } else if (update.transactions.some((tr) => tr.scrollIntoView)) {
            typing = update.docChanged;
        }

        // Keep waiting embeds at the same place in the text. -1: text typed
        // exactly where an embed is waiting goes after it, as it was pasted first.
        if (update.docChanged) {
            for (const spot of waitingEmbeds) {
                spot.pos = update.changes.mapPos(spot.pos, -1);
            }
        }

        if (update.docChanged && !settingText) {
            if (!dirty) {
                dirty = true;
                dotNetRef.invokeMethodAsync("OnEditorDirty").catch(() => {});
            }
            clearTimeout(timer);
            timer = setTimeout(sendNow, SAVE_DELAY_MS);
        }

        // Leaving the editor (clicking the sidebar, say) is a good moment to save:
        // don't make the user wait out the timer.
        if (update.focusChanged && !update.view.hasFocus && timer !== null) {
            sendNow();
        }
    }

    // Keeps the line being typed clear of the bottom of the sheet: while the
    // caret moves because of typing, the bottom TYPING_MARGIN of the sheet
    // counts as covered, so CodeMirror scrolls the caret above it. Only while
    // typing: dragging a selection near the bottom, or a click there, must not
    // make the page jump. scrollMargins asks the function each time it scrolls.
    let typing = false;
    const typingMargin = EditorView.scrollMargins.of(() =>
        typing && scroller ? { bottom: Math.round(scroller.clientHeight * TYPING_MARGIN) } : null);

    // An "extension" is one piece of editor behaviour. CodeMirror starts out
    // bare; everything it does comes from the list of extensions it is given.
    const extensions = [
        minimalSetup,                           // undo history, basic editing keys
        keymap.of([indentWithTab]),             // Tab indents instead of leaving the editor
        EditorView.lineWrapping,                // wrap long lines, like a text editor
        markdown({ base: markdownLanguage }),   // understand markdown (GitHub flavour)
        placeholder("Start writing…"),          // shown while the note is empty
        syntaxHighlighting(highlightStyle),
        linkAndTagTint,                         // [[links]] and #tags in the accent colour
        // The pop-up list for [[ and ![[ (Enter or a click picks a name,
        // Escape closes it). "override": ours is the only source of
        // suggestions, so the markdown package's own (HTML tag names) never
        // pop up.
        autocompletion({ override: [linkCompletions], icons: false }),
        fileHandlers,                           // pasted and dropped files
        theme,
        typingMargin,                           // the line being typed stays clear of the bottom
        EditorView.updateListener.of(onUpdate),
    ];

    const view = new EditorView({
        parent: element,
        state: EditorState.create({ doc: text, extensions }),
    });

    // ----- The sheet around the editor -----
    //
    // The parts of the page around the editor (see NoteEditor.razor): the
    // sheet's scrolling part, the sheet, and the element holding the sheets.
    const scroller = element.closest(".sheet-scroll");
    const sheet = element.closest(".sheet");
    const body = element.closest(".note-body");

    // --fill: how tall the editor must be to reach the bottom of the sheet,
    // so that the empty space below a short note is still the editor, and a
    // click there puts the caret at the end. It changes whenever the sheet
    // does (the window is resized, a message appears above the text), and a
    // ResizeObserver calls fit() each time that happens.
    function fit() {
        if (scroller) {
            const fill = scroller.clientHeight - element.offsetTop;
            element.style.setProperty("--fill", Math.max(0, fill) + "px");
        }
    }
    const resizeObserver = new ResizeObserver(fit);
    if (scroller) {
        resizeObserver.observe(scroller);
    }
    fit();

    // A click on the sheet that isn't on the text or a control (above the
    // first line, say) still puts the caret in the text, at the nearest place.
    // Clicks beside and below the text need nothing: they land on the editor
    // itself, which covers that space (see the theme above).
    function onSheetMouseDown(event) {
        if (event.button !== 0 || !scroller || scroller.offsetParent === null
            || element.offsetParent === null // Preview: the editor is hidden
            || event.target.closest(".cm-content, input, textarea, button, a, select, .menu, .sheet-bar, .note-message, .conflict-banner, .preview-pane")) {
            return;
        }
        // A click on the sheet's scrollbar is for the scrollbar.
        const box = scroller.getBoundingClientRect();
        if (event.clientX > box.left + scroller.clientLeft + scroller.clientWidth) {
            return;
        }
        event.preventDefault(); // stops the click taking the focus elsewhere
        const pos = view.posAtCoords({ x: event.clientX, y: event.clientY }, false);
        view.dispatch({ selection: { anchor: pos }, userEvent: "select.pointer" });
        view.focus();
    }
    sheet?.addEventListener("mousedown", onSheetMouseDown);

    // The mouse wheel over the empty desk beside the sheet scrolls the note,
    // as it would over the sheet. Left alone it would do nothing, since the
    // desk itself never scrolls. passive: false lets preventDefault work.
    function onDeskWheel(event) {
        if (!scroller || event.ctrlKey || event.target.closest(".sheet, .menu, .dialog")) {
            return;
        }
        // The wheel can count in pixels, lines or pages (deltaMode 0, 1, 2).
        const unit = event.deltaMode === 1 ? 16 * 1.6 : event.deltaMode === 2 ? scroller.clientHeight : 1;
        scroller.scrollBy({ top: event.deltaY * unit, left: 0 });
        event.preventDefault();
    }
    body?.addEventListener("wheel", onDeskWheel, { passive: false });

    // Ctrl+E (⌘E on a Mac) anywhere on the page, from the editor or the
    // preview: switch between Edit and Preview. The C# side decides which.
    // "true" listens in the capture phase, before the editor sees the key.
    function onKeyDown(event) {
        const mod = isMac ? event.metaKey && !event.ctrlKey : event.ctrlKey && !event.metaKey;
        if (!mod || event.altKey || event.shiftKey || event.key.toLowerCase() !== "e") {
            return;
        }
        event.preventDefault(); // the browser's own Ctrl+E is "search"
        if (event.repeat || document.querySelector(".dialog")) {
            return;
        }
        dotNetRef.invokeMethodAsync("ToggleViewFromKeyboard").catch(() => {});
    }
    document.addEventListener("keydown", onKeyDown, true);

    return {
        // Replace the whole text, e.g. with the other version after a conflict.
        // This must not count as an edit: the text came from the database, so
        // saving it straight back would be a pointless write, and would claim
        // there were unsaved changes when there are none.
        setText(newText) {
            clearTimer();
            dirty = false;
            // CodeMirror calls onUpdate during dispatch, before dispatch returns,
            // so the flag is set exactly while this change is being reported.
            settingText = true;
            try {
                view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: newText } });
            } finally {
                settingText = false;
            }
        },

        getText() {
            return view.state.doc.toString();
        },

        // For leaving the note: the text if there are changes not yet sent, else
        // null. Either way nothing is left waiting to be sent afterwards.
        takePending() {
            clearTimer();
            if (!dirty) {
                return null;
            }
            dirty = false;
            return view.state.doc.toString();
        },

        // The titles [[ offers: every other note in the vault.
        setNoteTitles(titles) {
            noteTitles = titles ?? [];
        },

        // The names ![[ offers: every file in the vault.
        setFileNames(names) {
            fileNames = names ?? [];
        },

        // After Ctrl+E back into Edit: typing carries on where the caret was.
        focus() {
            view.focus();
        },

        destroy() {
            destroyed = true;
            clearTimer();
            resizeObserver.disconnect();
            sheet?.removeEventListener("mousedown", onSheetMouseDown);
            body?.removeEventListener("wheel", onDeskWheel, { passive: false });
            document.removeEventListener("keydown", onKeyDown, true);
            view.destroy();
        },
    };
}
