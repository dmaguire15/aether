using Aether.Models;

namespace Aether.Services;

public enum EditorMode { Edit, Split, Preview }

// What the signed-in user's vault looks like right now: every folder and every
// note (without its text). One instance per browser tab, shared by the sidebar
// and the page beside it, so that a change made in one shows up in the other.
//
// Anything that changes a folder or note calls ReloadAsync afterwards;
// components that display the vault subscribe to OnChange and re-render.
public class VaultState(CurrentUser currentUser, FolderService folders, NoteService notes)
{
    private int? userId;

    public IReadOnlyList<Folder> Folders { get; private set; } = [];
    public IReadOnlyList<NoteSummary> Notes { get; private set; } = [];

    // False until the first ReloadAsync has finished.
    public bool Loaded { get; private set; }

    // How the note pane is split between editor and preview. Kept here so it
    // stays the same when you move from one note to another.
    public EditorMode EditorMode { get; set; } = EditorMode.Split;

    // Whether the sidebar's Tags section is folded shut. Here rather than in
    // the sidebar so it lasts for the whole session.
    public bool TagsCollapsed { get; set; }

    // Whether the "Linked from" bar under a note is open. Null until the user
    // first opens or closes it; until then it opens by itself when the note
    // has backlinks. Here because each note gets a fresh editor (and bar), and
    // the choice should carry over from note to note.
    public bool? BacklinksOpen { get; set; }

    public event Action? OnChange;

    // Tags, backlinks and the graph come from an index of every note's #tags
    // and [[links]], rebuilt whenever a note's text is saved. Saving text
    // leaves the tree alone, so it doesn't call ReloadAsync: that would redraw
    // the whole tree on every autosave (and could upset a rename in progress).
    // It raises this lighter signal instead, through NotifyIndexChanged.
    //
    // ReloadAsync raises it too, because a rename, move, trash or restore
    // changes which note a [[link]] points at. So a component that only shows
    // tags, backlinks or the graph needs to listen to this event alone.
    public event Action? OnIndexChange;

    public async Task<int> GetUserIdAsync() => userId ??= await currentUser.GetIdAsync();

    public async Task ReloadAsync()
    {
        var id = await GetUserIdAsync();
        Folders = await folders.GetFoldersAsync(id);
        Notes = await notes.GetSummariesAsync(id);
        Loaded = true;
        OnChange?.Invoke();
        OnIndexChange?.Invoke();
    }

    // Called by the note editor each time it has saved a note's text.
    public void NotifyIndexChanged() => OnIndexChange?.Invoke();
}
