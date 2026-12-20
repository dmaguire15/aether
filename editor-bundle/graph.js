// The graph view's drawing library, force-graph, re-exported so esbuild can
// pack it (and the d3 pieces it uses) into the single file
// Aether/wwwroot/lib/force-graph/force-graph.js, which Graph.razor.js
// imports. A file of its own, separate from codemirror.js, so a note page
// never downloads the graph library and the graph page never downloads the
// editor. The names below are a contract with Graph.razor.js: don't rename them.
export { default as ForceGraph } from "force-graph";

// Two extra forces for the layout, from the same physics package force-graph
// uses: each pulls every dot gently towards the middle, so notes without links
// stay near the rest instead of drifting off.
export { forceX, forceY } from "d3-force-3d";
