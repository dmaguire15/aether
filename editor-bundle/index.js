// Everything the note editor needs from CodeMirror, re-exported from one place.
// esbuild bundles this file (and all the packages it pulls in) into a single
// codemirror.js, so the browser loads one file and needs no Node at runtime.
// The names below are a contract with the editor's own JavaScript: don't rename them.
export { EditorView, minimalSetup } from "codemirror";
export { EditorState } from "@codemirror/state";
export { keymap, placeholder, Decoration, MatchDecorator, ViewPlugin } from "@codemirror/view";
export { indentWithTab } from "@codemirror/commands";
export { syntaxHighlighting, HighlightStyle } from "@codemirror/language";
export { markdown, markdownLanguage } from "@codemirror/lang-markdown";
export { autocompletion } from "@codemirror/autocomplete";
export { tags } from "@lezer/highlight";
