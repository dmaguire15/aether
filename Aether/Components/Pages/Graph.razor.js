// The browser half of Graph.razor: the picture of the vault, a dot for every
// note and a line for every [[link]].
//
// force-graph (wwwroot/lib/force-graph, built in editor-bundle) does the hard
// parts: a physics simulation that pushes dots apart and pulls linked dots
// together until the picture settles, and dragging, panning and zooming with
// the mouse or fingers. We tell it how to draw a dot and a line, and react to
// hovering and clicking.
//
// Like NoteEditor.razor.js, the C# side calls create() once and gets back an
// object with methods to call later (setData, updateColours, destroy).

import { ForceGraph, forceX, forceY } from "/lib/force-graph/force-graph.js";

// Titles are drawn beside the dots in a vault this small, whatever the zoom.
const ALWAYS_LABEL_UP_TO = 40;

// In a bigger vault, only once zoomed in this far (1 = the starting size).
const LABEL_ZOOM = 1.6;

// Longer titles are cut short, with "…".
const MAX_LABEL_LENGTH = 40;

// The empty space kept around the picture when it is fitted to the pane, in
// screen pixels, and the zoom limits for that fit (a vault of two notes
// shouldn't fill the screen with two giant dots).
const FIT_PADDING = 60;
const FIT_MIN_ZOOM = 0.2;
const FIT_MAX_ZOOM = 2.5;

// element: the empty div Blazor rendered for us. dotNetRef: the Graph
// component, for opening a note when its dot is clicked.
export function create(element, dotNetRef) {
    // The page was left while the graph was starting.
    if (!element) {
        return null;
    }

    let colours = readColours(element);

    // The dots as force-graph holds them. It adds x and y (and speeds) to each
    // object as it moves them; keeping the same objects across updates is
    // what keeps the picture in place when a link is added.
    let nodes = [];

    // For each note id, the ids of the notes a line joins it to.
    let neighbours = new Map();

    // The dot under the pointer, or null.
    let hovered = null;

    // Whether the user has panned or zoomed. Until they do, the picture is
    // fitted to the pane once it has settled; afterwards it is left alone.
    let userMoved = false;
    let firstLayout = true;

    // Removes every listener added below in one go (see destroy).
    const listeners = new AbortController();

    const graph = new ForceGraph(element)
        .width(element.clientWidth)
        .height(element.clientHeight)
        // No tooltip: force-graph would put the title in as HTML. We draw the
        // titles ourselves (drawNode), as text on the canvas.
        .nodeLabel(() => "")
        .nodeCanvasObjectMode(() => "replace")
        .nodeCanvasObject(drawNode)
        .nodePointerAreaPaint(paintNodeArea)
        .linkCanvasObjectMode(() => "replace")
        .linkCanvasObject(drawLink)
        .onNodeHover((node) => {
            hovered = node ?? null;
            redraw();
        })
        .onNodeClick((node) => {
            // .catch: the component may be gone already.
            dotNetRef.invokeMethodAsync("OpenNote", node.id).catch(() => {});
        })
        // Lay the picture out a little before showing it, so it doesn't
        // start as a tangle in the middle; fit it to the pane on the first
        // step shown, and once more when it has settled.
        .warmupTicks(60)
        .cooldownTime(4000)
        .onEngineTick(() => {
            if (firstLayout) {
                firstLayout = false;
                fit(0);
            }
        })
        .onEngineStop(() => {
            if (!userMoved) {
                fit(400);
            }
        });

    // The physics. "charge" pushes every dot away from every other (but not
    // beyond 400 units, so far-off groups don't keep drifting apart); "link"
    // is the length each line tries to be; "x" and "y" pull everything gently
    // to the middle.
    graph.d3Force("charge").strength(-90).distanceMax(400);
    graph.d3Force("link").distance(45);
    graph.d3Force("x", forceX(0).strength(0.06));
    graph.d3Force("y", forceY(0).strength(0.06));

    // Any wheel turn, drag or pinch on the canvas is the user taking over.
    for (const type of ["wheel", "pointerdown", "touchstart"]) {
        element.addEventListener(type, () => { userMoved = true; }, { signal: listeners.signal, passive: true });
    }

    // The pane changes size when the window does, or when the phone turns.
    // A pane that is hidden (size 0) is left alone until it shows again.
    const resizeObserver = new ResizeObserver(() => {
        const width = element.clientWidth;
        const height = element.clientHeight;
        if (width > 0 && height > 0) {
            graph.width(width).height(height);
        }
    });
    resizeObserver.observe(element);

    // ----- Drawing -----

    // force-graph redraws when the dots move, and otherwise only when one of
    // its own settings changes. Hovering and a new theme change nothing it
    // knows about, so after them we set the drawing function again (to the
    // same function), which counts as a change and makes it redraw.
    function redraw() {
        graph.nodeCanvasObject(drawNode);
    }

    function radius(node) {
        // A little bigger for every link, but not much: 2.5 for a loose note,
        // about 7 for one with ten links.
        return 2.5 + Math.sqrt(node.degree) * 1.4;
    }

    // While a dot is hovered: it and its neighbours stand out, the rest fade.
    function isNearHovered(node) {
        return node === hovered || neighbours.get(hovered.id)?.has(node.id);
    }

    // scale: the current zoom. The canvas is already zoomed, so anything that
    // should stay the same size on screen (text, line widths) is divided by it.
    function drawNode(node, ctx, scale) {
        const r = radius(node);
        const faded = hovered !== null && !isNearHovered(node);

        ctx.globalAlpha = faded ? 0.15 : 1;
        ctx.beginPath();
        ctx.arc(node.x, node.y, r, 0, 2 * Math.PI);
        // Notes without links are drawn in the muted colour.
        ctx.fillStyle = node.degree > 0 || node === hovered ? colours.accent : colours.muted;
        ctx.fill();

        if (node === hovered) {
            ctx.lineWidth = 2 / scale;
            ctx.strokeStyle = colours.text;
            ctx.stroke();
        }

        const showLabel = nodes.length <= ALWAYS_LABEL_UP_TO
            || scale >= LABEL_ZOOM
            || (hovered !== null && isNearHovered(node));
        if (showLabel) {
            const fontSize = 12 / scale;
            ctx.font = `${fontSize}px system-ui, -apple-system, "Segoe UI", sans-serif`;
            ctx.textAlign = "center";
            ctx.textBaseline = "top";
            const label = shorten(node.title);
            const y = node.y + r + 3 / scale;

            // A rim in the background colour around the letters keeps them
            // readable where they cross a line.
            ctx.lineJoin = "round";
            ctx.lineWidth = 3 / scale;
            ctx.strokeStyle = colours.bg;
            ctx.strokeText(label, node.x, y);
            ctx.fillStyle = colours.text;
            ctx.fillText(label, node.x, y);
        }

        ctx.globalAlpha = 1;
    }

    // The area that counts as "on the dot" for hovering and clicking. force-
    // graph paints it, invisibly, in a colour of its choosing that stands for
    // this node. A little bigger than the dot, so small dots are easy to hit.
    function paintNodeArea(node, colour, ctx, scale) {
        ctx.fillStyle = colour;
        ctx.beginPath();
        ctx.arc(node.x, node.y, radius(node) + 3 / scale, 0, 2 * Math.PI);
        ctx.fill();
    }

    // force-graph has replaced link.source and link.target with the node
    // objects themselves by the time this runs.
    function drawLink(link, ctx, scale) {
        const { source, target } = link;
        const touchesHovered = hovered !== null && (source === hovered || target === hovered);

        ctx.globalAlpha = hovered === null ? 0.6 : touchesHovered ? 0.95 : 0.08;
        ctx.strokeStyle = touchesHovered ? colours.accent : colours.muted;
        ctx.lineWidth = (touchesHovered ? 1.6 : 1) / scale;
        ctx.beginPath();
        ctx.moveTo(source.x, source.y);
        ctx.lineTo(target.x, target.y);
        ctx.stroke();
        ctx.globalAlpha = 1;
    }

    // Centres the picture and zooms so it fills the pane, within limits.
    // duration: how long the movement takes, in milliseconds (0 = at once).
    function fit(duration) {
        const box = graph.getGraphBbox();
        const width = element.clientWidth;
        const height = element.clientHeight;
        if (!box || width === 0 || height === 0) {
            return;
        }

        const spanX = Math.max(box.x[1] - box.x[0], 1);
        const spanY = Math.max(box.y[1] - box.y[0], 1);
        const zoom = Math.min((width - 2 * FIT_PADDING) / spanX, (height - 2 * FIT_PADDING) / spanY);

        graph.centerAt((box.x[0] + box.x[1]) / 2, (box.y[0] + box.y[1]) / 2, duration);
        graph.zoom(Math.min(Math.max(zoom, FIT_MIN_ZOOM), FIT_MAX_ZOOM), duration);
    }

    return {
        // data: { nodes: [{ id, title, folderId }], edges: [{ sourceId, targetId }] },
        // as the C# VaultGraph record arrives here.
        setData(data) {
            const old = new Map(nodes.map((node) => [node.id, node]));
            nodes = data.nodes.map((n) => {
                const node = old.get(n.id) ?? { id: n.id };
                node.title = n.title;
                return node;
            });

            neighbours = new Map(nodes.map((node) => [node.id, new Set()]));
            for (const edge of data.edges) {
                neighbours.get(edge.sourceId)?.add(edge.targetId);
                neighbours.get(edge.targetId)?.add(edge.sourceId);
            }
            for (const node of nodes) {
                node.degree = neighbours.get(node.id).size;
            }

            // The hovered note may just have gone to the trash.
            if (hovered !== null && !neighbours.has(hovered.id)) {
                hovered = null;
            }

            const links = data.edges.map((edge) => ({ source: edge.sourceId, target: edge.targetId }));
            graph.graphData({ nodes, links });
        },

        // The theme was switched: read the colours again.
        updateColours() {
            colours = readColours(element);
            redraw();
        },

        destroy() {
            listeners.abort();
            resizeObserver.disconnect();
            // Stops the animation and the physics, and lets go of the data.
            graph._destructor();
        },
    };
}

// The theme's colours, from the CSS variables on .app-root (see app.css). A
// canvas can't use var(--accent) itself, so the values are read out here, and
// again whenever the theme changes.
function readColours(element) {
    const style = getComputedStyle(element.closest(".app-root") ?? document.documentElement);
    const read = (name, fallback) => style.getPropertyValue(name).trim() || fallback;
    return {
        accent: read("--accent", "#4f46e5"),
        text: read("--text", "#1a1a2e"),
        muted: read("--muted", "#8a8a9e"),
        bg: read("--bg", "#ffffff"),
    };
}

function shorten(title) {
    return title.length > MAX_LABEL_LENGTH ? title.slice(0, MAX_LABEL_LENGTH - 1) + "…" : title;
}
