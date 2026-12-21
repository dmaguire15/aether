// Small helpers for the whole page that belong to no one component. App.razor
// loads this once, as a plain script (not a module), after Blazor's own.
//
// The (() => { ... })() around everything is a function that runs at once;
// it keeps these names out of the page's global scope.

(() => {
    const root = document.documentElement;

    // ----- 1. ⌘ or Ctrl -----
    // Menus show keyboard shortcuts. Apple keyboards say ⌘ where others say
    // Ctrl; app.css shows one spelling or the other depending on this class.
    if (/Mac|iPhone|iPad|iPod/.test(navigator.platform || navigator.userAgent)) {
        root.classList.add("mac");
    }

    // ----- 2. Switching theme in one step -----
    // Every control fades its colours on hover. When the whole theme changes
    // at once, each of those fades would run too, and the page would smear
    // from dark to light over a quarter second. So as soon as the dark class
    // on .app-root changes, .theme-switching (app.css) turns all transitions
    // off for one frame.
    //
    // A MutationObserver is told about changes to the page's elements; this
    // one hears about every class change. Its callback runs before the
    // browser next draws the page, so the switch is drawn without transitions.
    let wasDark = null;
    new MutationObserver(() => {
        const app = document.querySelector(".app-root");
        if (!app) {
            return;
        }
        const dark = app.classList.contains("dark");
        if (wasDark !== null && dark !== wasDark) {
            root.classList.add("theme-switching");
            // Two frames: one drawn with the new colours, then transitions back on.
            requestAnimationFrame(() => requestAnimationFrame(() => root.classList.remove("theme-switching")));
        }
        wasDark = dark;
    }).observe(document.body, { subtree: true, childList: true, attributes: true, attributeFilter: ["class"] });

    // ----- 3. The on-screen keyboard -----
    // On a phone the keyboard covers the bottom of the screen; on an iPhone the
    // page doesn't get shorter, the keyboard is simply drawn over it. The
    // "visual viewport" is the part still visible. Its height goes into
    // --app-height, which the main screen uses as its height (vault.css), so
    // the note's sheet ends at the top of the keyboard and the editor keeps
    // the line being typed above it. Only on touch screens, and not while the
    // page is pinch-zoomed (then the visual viewport is small for another
    // reason).
    const viewport = window.visualViewport;
    const touch = window.matchMedia("(pointer: coarse)");
    function fitToViewport() {
        if (!viewport || !touch.matches || Math.abs(viewport.scale - 1) > 0.01) {
            root.style.removeProperty("--app-height");
            return;
        }
        root.style.setProperty("--app-height", Math.round(viewport.height) + "px");
    }
    viewport?.addEventListener("resize", fitToViewport);
    touch.addEventListener?.("change", fitToViewport);
    fitToViewport();

    // ----- 4. The "reconnecting" panel's buttons (App.razor) -----
    // Blazor.reconnect() tries the old connection again; resumeCircuit()
    // starts a fresh one for a page the server paused or forgot. Either
    // returns false when it can't, and then only a reload will do.
    document.addEventListener("click", async (event) => {
        const button = event.target.closest?.("[data-reconnect]");
        if (!button) {
            return;
        }
        const action = button.dataset.reconnect;
        if (action === "reload") {
            location.reload();
            return;
        }
        try {
            const ok = action === "resume" ? await Blazor.resumeCircuit() : await Blazor.reconnect();
            if (!ok && !(await Blazor.resumeCircuit?.())) {
                location.reload();
            }
        } catch {
            location.reload();
        }
    });
})();
