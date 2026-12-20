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

    public event Action? OnChange;

    public async Task<int> GetUserIdAsync() => userId ??= await currentUser.GetIdAsync();

    public async Task ReloadAsync()
    {
        var id = await GetUserIdAsync();
        Folders = await folders.GetFoldersAsync(id);
        Notes = await notes.GetSummariesAsync(id);
        Loaded = true;
        OnChange?.Invoke();
    }
}
