// The browser half of NoteEditor.razor: the CodeMirror editor itself.
//
// A file named after a component with ".js" on the end is a "collocated" module.
// The build serves it at /Components/Vault/NoteEditor.razor.js, and NoteEditor
// loads it with import(), the browser's way of loading a JavaScript module.
//
// The C# side calls create() once, and gets back an object whose methods
// (setText, getText, takePending, setNoteTitles, destroy) it can call later.
// In the other direction we call the component's [JSInvokable] methods
// through dotNetRef.

import { EditorView, EditorState, keymap, placeholder, minimalSetup, indentWithTab,
         markdown, markdownLanguage, syntaxHighlighting, HighlightStyle, tags,
         autocompletion, Decoration, MatchDecorator, ViewPlugin }
    from "/lib/codemirror/codemirror.js";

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
// are CSS selectors for parts of the editor CodeMirror creates.
const theme = EditorView.theme({
    "&": {
        height: "100%", // fill the pane; the scroller inside does the scrolling
        backgroundColor: "transparent", // the pane behind supplies the colour
        color: "var(--text)",
        fontSize: "1.05rem",
    },
    "&.cm-focused": {
        outline: "none",
    },
    ".cm-scroller": {
        overflow: "auto",
        fontFamily: "inherit", // the app's font, not CodeMirror's default monospace
        lineHeight: "1.7",
    },
    // The text column: a readable width, centred. Matches .markdown-body in
    // editor.css so the editor and preview line up.
    ".cm-content": {
        maxWidth: "46rem",
        margin: "0 auto",
        padding: "2rem 1.5rem",
        caretColor: "var(--text)",
    },
    ".cm-cursor, .cm-dropCursor": {
        borderLeftColor: "var(--text)",
    },
    "&.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground, .cm-selectionBackground, .cm-content ::selection": {
        backgroundColor: "color-mix(in srgb, var(--accent) 25%, transparent)",
    },
    ".cm-placeholder": {
        color: "var(--muted)",
    },
    // [[links]] and #tags in the text (see linkAndTagTint below).
    ".cm-wiki-link, .cm-tag": {
        color: "var(--accent)",
    },
    // The list of note titles that [[ opens (see noteTitleCompletions below).
    // CodeMirror's own colours are fixed greys and blues; these follow the theme.
    ".cm-tooltip.cm-tooltip-autocomplete": {
        backgroundColor: "var(--bg)",
        color: "var(--text)",
        border: "1px solid var(--border)",
        borderRadius: "8px",
        padding: "0.25rem",
        boxShadow: "0 6px 20px color-mix(in srgb, var(--text) 18%, transparent)",
    },
    ".cm-tooltip.cm-tooltip-autocomplete > ul": {
        fontFamily: "inherit",
        maxHeight: "14rem",
        maxWidth: "min(24rem, 80vw)",
    },
    ".cm-tooltip.cm-tooltip-autocomplete > ul > li": {
        padding: "0.3rem 0.6rem",
        borderRadius: "6px",
        lineHeight: "1.4",
    },
    ".cm-tooltip.cm-tooltip-autocomplete > ul > li[aria-selected]": {
        backgroundColor: "color-mix(in srgb, var(--accent) 22%, transparent)",
        color: "var(--text)",
    },
    ".cm-completionMatchedText": {
        textDecoration: "none",
        fontWeight: "600",
        color: "var(--accent)",
    },
});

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
//    that note and open it.
//
// 2. Links that start with "#". There are two kinds: a jump to a heading in
//    the same note ("#tasks"; MarkdownRenderer gives every heading an id), and
//    a link MarkdownRenderer made harmless by changing its address to "#". The
//    page has <base href="/">, so the browser reads "#tasks" as "/#tasks", and
//    Blazor would leave the note for the home page. Instead we scroll the
//    preview to the heading ourselves, or do nothing for a bare "#".
export function handlePreviewLinks(preview, dotNetRef) {
    // The note was closed while the editor was still starting, so the page
    // element is already gone. Nothing to do, and not worth an error.
    if (!preview) {
        return;
    }

    preview.addEventListener("click", (event) => {
        const missing = event.target.closest(".wiki-link.missing");
        if (missing) {
            // .catch: the component may be gone already (see sendNow below).
            dotNetRef.invokeMethodAsync("CreateLinkedNoteAsync", missing.dataset.target ?? missing.textContent)
                .catch(() => {});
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

    // The titles of the other notes in the vault, for completing [[links]].
    // The C# side sends them with setNoteTitles, and again whenever the vault
    // changes.
    let noteTitles = [];

    // Offers note titles while a [[link]] is being typed. CodeMirror calls this
    // after each keystroke; returning null means "nothing to offer", and no
    // list opens. So it returns null unless the cursor is inside a "[[" that
    // hasn't been closed yet, on the same line.
    function noteTitleCompletions(context) {
        const line = context.state.doc.lineAt(context.pos);
        const before = line.text.slice(0, context.pos - line.from);
        const open = before.lastIndexOf("[[");
        if (open < 0) {
            return null;
        }

        // What has been typed of the title so far. A bracket in it means the
        // link was closed (or isn't one); after '|' or '#' comes a label or a
        // heading, not the title.
        const typed = before.slice(open + 2);
        if (/[\[\]|#]/.test(typed)) {
            return null;
        }

        // The cursor may be in the middle of a link that already exists
        // ("[[Me|eting]]"). Then the rest of the old title is replaced too, and
        // no second "]]" is added.
        const after = line.text.slice(context.pos - line.from);
        const restOfTitle = /^[^\[\]|#]*/.exec(after)[0];
        const closed = /^(\]\]|\||#)/.test(after.slice(restOfTitle.length));

        return {
            from: line.from + open + 2,
            to: context.pos + restOfTitle.length,
            // CodeMirror filters these by what has been typed, and highlights
            // the matching letters. apply is what goes into the text.
            options: noteTitles.map((title) => ({ label: title, apply: closed ? title : title + "]]" })),
            // While the typing still looks like this, the same list is filtered
            // further instead of asking this function again.
            validFor: /^[^\[\]|#]*$/,
        };
    }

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
        // The pop-up list for [[ (Enter or a click picks a title, Escape
        // closes it). "override": ours is the only source of suggestions, so
        // the markdown package's own (HTML tag names) never pop up.
        autocompletion({ override: [noteTitleCompletions], icons: false }),
        theme,
        EditorView.updateListener.of(onUpdate),
    ];

    const view = new EditorView({
        parent: element,
        state: EditorState.create({ doc: text, extensions }),
    });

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

        destroy() {
            clearTimer();
            view.destroy();
        },
    };
}
