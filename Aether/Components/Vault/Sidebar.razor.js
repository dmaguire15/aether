// The browser half of Sidebar.razor: placing a row's ⋯ menu.
//
// This has to be JavaScript because Blazor on the server cannot see the page:
// it doesn't know how tall the menu is, or how much of the tree is scrolled
// into view. Only the browser can measure that.

// Called once each time a menu has been drawn. The menu normally hangs below
// its row. If that would put it past the bottom of the visible tree, and
// there is more room above the row, flip it above the row instead. (The
// tree must never scroll to make room: it would move the rows, and the
// menu, out from under the mouse.)
//
// The menu starts out invisible (see .tree-menu in vault.css) so that it
// doesn't show in the wrong place first; "placed" makes it visible.
//
// The classes are added here, not by Blazor, so the change takes effect
// without another trip to the server. Blazor won't undo them: the menu's
// class is fixed text in the markup, which Blazor never rewrites.
export function placeMenu(menu) {
    if (!menu) {
        return; // the menu was closed again before this ran
    }

    const tree = menu.closest(".sidebar-tree");
    if (tree) {
        const treeBox = tree.getBoundingClientRect();
        const menuBox = menu.getBoundingClientRect();
        const rowBox = menu.parentElement.getBoundingClientRect();

        const roomBelow = treeBox.bottom - rowBox.bottom;
        const roomAbove = rowBox.top - treeBox.top;

        if (menuBox.bottom > treeBox.bottom && roomAbove > roomBelow) {
            menu.classList.add("up");
        }
    }

    menu.classList.add("placed");
}
