# editor-bundle

This folder builds the two JavaScript libraries Aether serves from `Aether/wwwroot/lib`, each packed by esbuild into a single minified ES module:

| Built file | Entry file | What it is | Used by |
| --- | --- | --- | --- |
| `Aether/wwwroot/lib/codemirror/codemirror.js` | `index.js` | CodeMirror 6, the note editor's text component, with markdown support and autocompletion | `Components/Vault/NoteEditor.razor.js` |
| `Aether/wwwroot/lib/force-graph/force-graph.js` | `graph.js` | force-graph, which draws and animates the graph view (dots, lines, pan, zoom, drag), plus two d3 forces | `Components/Pages/Graph.razor.js` |

Each entry file lists exactly what its users are allowed to import:

- `index.js`: `EditorView`, `minimalSetup`, `EditorState`, `keymap`, `placeholder`, `Decoration`, `MatchDecorator`, `ViewPlugin`, `indentWithTab`, `syntaxHighlighting`, `HighlightStyle`, `markdown`, `markdownLanguage`, `autocompletion`, `tags`.
- `graph.js`: `ForceGraph`, `forceX`, `forceY`.

They are separate files so a note page never downloads the graph library and the graph page never downloads the editor.

The built files are committed to git, so nobody needs Node to build or run Aether. You only need Node if you want to update a library or change an entry file. To rebuild both:

```
npm install
npm run build
```

`npm run build:editor` and `npm run build:graph` rebuild just one of them.
