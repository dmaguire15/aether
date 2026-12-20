// The browser half of NoteEditor.razor: the CodeMirror editor itself.
//
// A file named after a component with ".js" on the end is a "collocated" module.
// The build serves it at /Components/Vault/NoteEditor.razor.js, and NoteEditor
// loads it with import(), the browser's way of loading a JavaScript module.
//
// The C# side calls create() once, and gets back an object whose methods
// (setText, getText, takePending, destroy) it can call later. In the other
// direction we call the component's [JSInvokable] methods through dotNetRef.

import { EditorView, EditorState, keymap, placeholder, minimalSetup, indentWithTab,
         markdown, markdownLanguage, syntaxHighlighting, HighlightStyle, tags }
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
});

// Makes links in the preview that start with "#" work. There are two kinds: a
// jump to a heading in the same note ("#tasks"; MarkdownRenderer gives every
// heading an id), and a link MarkdownRenderer made harmless by changing its
// address to "#". The page has <base href="/">, so the browser reads "#tasks"
// as "/#tasks", and Blazor would leave the note for the home page. Instead we
// scroll the preview to the heading ourselves, or do nothing for a bare "#".
// Other links are left alone.
export function handlePreviewLinks(preview) {
    // The note was closed while the editor was still starting, so the page
    // element is already gone. Nothing to do, and not worth an error.
    if (!preview) {
        return;
    }

    preview.addEventListener("click", (event) => {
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

        destroy() {
            clearTimer();
            view.destroy();
        },
    };
}
