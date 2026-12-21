using Aether.Models;

namespace Aether.Services;

public enum EditorMode { Edit, Split, Preview }

// What the signed-in user's vault looks like right now: every folder, every
// note (without its text) and every uploaded file. One instance per browser
// tab, shared by the sidebar and the page beside it, so that a change made in
// one shows up in the other.
//
// Anything that changes a folder, note or file calls ReloadAsync afterwards;
// components that display the vault subscribe to OnChange and re-render.
//
// Other tabs hear about it too. ReloadAsync (and NotifyIndexChanged) tell
// VaultEvents, the one listener for the whole server, that this user's vault
// changed; every other VaultState of the same user hears that and reloads
// itself, which re-renders its own tab. See "Changes made elsewhere" below.
public sealed class VaultState : IDisposable
{
    // How long to wait, after hearing of a change elsewhere, before reloading.
    // Changes come in bursts (ten files from one upload, a save every pause in
    // typing); everything heard during the wait is caught by one reload.
    private static readonly TimeSpan ElsewhereDelay = TimeSpan.FromMilliseconds(300);

    private readonly CurrentUser currentUser;
    private readonly FolderService folders;
    private readonly NoteService notes;
    private readonly FileService files;
    private readonly VaultEvents events;
    private readonly ILogger<VaultState> logger;

    private int? userId;

    public VaultState(
        CurrentUser currentUser, FolderService folders, NoteService notes, FileService files,
        VaultEvents events, ILogger<VaultState> logger)
    {
        this.currentUser = currentUser;
        this.folders = folders;
        this.notes = notes;
        this.files = files;
        this.events = events;
        this.logger = logger;

        events.Changed += OnChangedElsewhere;
    }

    public IReadOnlyList<Folder> Folders { get; private set; } = [];
    public IReadOnlyList<NoteSummary> Notes { get; private set; } = [];
    public IReadOnlyList<FileSummary> Files { get; private set; } = [];

    // How much the user has stored, for the line at the bottom of the sidebar.
    // Null until the first load.
    public StorageUsage? Usage { get; private set; }

    // False until the first load has finished.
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

    // Raised after every reload. Like OnIndexChange, it can be raised while a
    // component is in the middle of something else (by another component, or
    // by a change made in another tab), so every handler re-renders through
    // InvokeAsync.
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

    // The first load, when the tab opens. Nothing has changed, so the other
    // tabs aren't told.
    public Task LoadAsync() => RefreshAsync(tellOtherTabs: false);

    // After a change made in this tab: reload, and tell the user's other tabs
    // to do the same.
    public Task ReloadAsync() => RefreshAsync(tellOtherTabs: true);

    // Called by the note editor each time it has saved a note's text.
    public void NotifyIndexChanged()
    {
        OnIndexChange?.Invoke();
        if (userId is int id)
            events.NotifyChanged(id, this);
    }

    // Every refresh takes the next number. Two refreshes can overlap (each
    // waits for the database), and the older one may finish last; it is then
    // dropped, so the vault never steps back to an older state. Either way,
    // when a refresh returns, what is shown is at least as new as what it read.
    private int refreshNumber;
    private int shownNumber;

    private async Task RefreshAsync(bool tellOtherTabs)
    {
        var id = await GetUserIdAsync();

        // See "Changes made elsewhere". The first call comes from VaultLayout,
        // on this tab's own dispatcher, which is what Current is right then.
        circuitContext ??= SynchronizationContext.Current;

        if (tellOtherTabs)
            events.NotifyChanged(id, this);

        var number = ++refreshNumber;
        var newFolders = await folders.GetFoldersAsync(id);
        var newNotes = await notes.GetSummariesAsync(id);
        var newFiles = await files.GetSummariesAsync(id);
        var newUsage = await files.GetUsageAsync(id);
        if (number < shownNumber)
            return;
        shownNumber = number;

        Folders = newFolders;
        Notes = newNotes;
        Files = newFiles;
        Usage = newUsage;
        Loaded = true;
        OnChange?.Invoke();
        OnIndexChange?.Invoke();
    }

    // ----- Changes made elsewhere -----
    //
    // VaultEvents calls OnChangedElsewhere on the thread of whoever made the
    // change: another tab's dispatcher, or a request to the API. Blazor runs
    // each tab's components one piece of work at a time, on that tab's own
    // dispatcher, and they read Folders, Notes and Files while they render, so
    // those must only change on this tab's dispatcher, never from another
    // thread halfway through a render.
    //
    // A scoped service has no InvokeAsync of its own, as components do. But
    // while Blazor runs a tab's work, SynchronizationContext.Current is that
    // tab's dispatcher, and Post() queues work onto it. RefreshAsync keeps
    // hold of it the first time it runs (from VaultLayout), and the reload
    // below is posted there. The events it raises then reach the components
    // on their own dispatcher; they still go through InvokeAsync, which costs
    // nothing when already there.

    // This tab's dispatcher. Null until the first load.
    private SynchronizationContext? circuitContext;

    // 1 while a reload for a change elsewhere is queued and hasn't started
    // reading yet; 0 otherwise. Interlocked, because changes can be heard on
    // several threads at once.
    private int elsewhereReloadQueued;

    // Set when the tab's services are disposed; work still queued then stops.
    private volatile bool disposed;

    private void OnChangedElsewhere(int changedUserId, object? source)
    {
        // Our own change (we have reloaded already), another user's vault, or
        // a tab that hasn't loaded yet (its first load will see the change).
        if (ReferenceEquals(source, this) || changedUserId != userId || disposed)
            return;
        if (circuitContext is not { } context)
            return;

        // One queued reload covers any number of changes heard before it starts.
        if (Interlocked.Exchange(ref elsewhereReloadQueued, 1) == 1)
            return;

        context.Post(_ => _ = ReloadForChangeElsewhereAsync(), null);
    }

    private async Task ReloadForChangeElsewhereAsync()
    {
        try
        {
            await Task.Delay(ElsewhereDelay);

            // From here on a new change queues a new reload, because this one
            // may already have read past it.
            Interlocked.Exchange(ref elsewhereReloadQueued, 0);
            if (disposed)
                return;

            // Not told on to the other tabs: they heard the same change, and
            // passing it on would bounce it back and forth for ever.
            await RefreshAsync(tellOtherTabs: false);
        }
        catch (Exception ex)
        {
            // Nobody is waiting on this to report to, and an exception thrown
            // onto the dispatcher would end the tab's connection. The tab simply
            // stays as it was until its next change.
            logger.LogWarning(ex, "Couldn't reload the vault after a change made elsewhere.");
        }
    }

    // Blazor disposes a tab's scoped services when its connection ends. Without
    // this the server-wide VaultEvents would keep this object alive, and keep
    // calling it, for as long as the server runs.
    public void Dispose()
    {
        disposed = true;
        events.Changed -= OnChangedElsewhere;
    }
}
