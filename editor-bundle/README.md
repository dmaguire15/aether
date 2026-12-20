# editor-bundle

This folder builds the single file `Aether/wwwroot/lib/codemirror/codemirror.js`, which contains CodeMirror 6 (the note editor's text component). `index.js` lists what the editor's JavaScript is allowed to import, and esbuild packs it all into one minified file.

The built file is committed to git, so nobody needs Node to build or run Aether. You only need Node if you want to update CodeMirror or change `index.js`. To rebuild:

```
npm install
npm run build
```
