using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Claims;
using Aether.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aether.Tests;

// How a tab's VaultState hears about changes made somewhere else: in another
// tab, or through the API. Each "tab" here runs on a thread of its own,
// standing in for the dispatcher Blazor gives every browser tab, so the tests
// can check that a reload happens on the tab's own thread, never on the thread
// of whoever made the change.
[Collection(DatabaseCollection.Name)]
public sealed class VaultStateTests(TestDatabase db) : IDisposable
{
    // Comfortably longer than VaultState's 300 ms wait plus one reload. Tests
    // that check something did NOT happen wait this long before looking.
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1.5);

    private readonly TestFileStorage store = new();
    private readonly VaultEvents events = new(NullLogger<VaultEvents>.Instance);
    private readonly NoteService notes = new(db);
    private readonly List<Tab> tabs = [];

    public void Dispose()
    {
        foreach (var tab in tabs)
            tab.Dispose();
        store.Dispose();
    }

    // Opens a tab for the user and waits for its first load, as VaultLayout
    // does. Changes are counted from then on.
    private async Task<Tab> OpenTabAsync(int userId)
    {
        var tab = new Tab(userId, db, store, events);
        tabs.Add(tab);
        await tab.RunAsync(() => tab.Vault.LoadAsync());
        tab.StartCounting();
        return tab;
    }

    [Fact]
    public async Task A_change_in_another_tab_reloads_this_one_on_its_own_thread()
    {
        var user = await db.AddUserAsync();
        var a = await OpenTabAsync(user);
        var b = await OpenTabAsync(user);

        await a.RunAsync(async () =>
        {
            await notes.CreateAsync(user, null, "Written in tab A");
            await a.Vault.ReloadAsync();
        });

        Assert.True(await b.WaitForChangeAsync());
        Assert.Contains(b.Vault.Notes, n => n.Title == "Written in tab A");
        Assert.All(b.ChangeThreads, thread => Assert.Equal(b.ThreadId, thread));
    }

    [Fact]
    public async Task A_change_through_the_api_reloads_every_tab()
    {
        var user = await db.AddUserAsync();
        var a = await OpenTabAsync(user);
        var b = await OpenTabAsync(user);

        // As the API does it: from a request's thread, with no source.
        await notes.CreateAsync(user, null, "From the phone");
        events.NotifyChanged(user, null);

        Assert.True(await a.WaitForChangeAsync());
        Assert.True(await b.WaitForChangeAsync());
        Assert.Contains(a.Vault.Notes, n => n.Title == "From the phone");
        Assert.All(a.ChangeThreads, thread => Assert.Equal(a.ThreadId, thread));
        Assert.All(b.ChangeThreads, thread => Assert.Equal(b.ThreadId, thread));
    }

    [Fact]
    public async Task A_tab_does_not_reload_a_second_time_for_its_own_change()
    {
        var user = await db.AddUserAsync();
        var a = await OpenTabAsync(user);

        await a.RunAsync(() => a.Vault.ReloadAsync());
        await Task.Delay(Settle);

        Assert.Equal(1, a.Changes);
    }

    [Fact]
    public async Task Another_users_changes_are_ignored()
    {
        var a = await OpenTabAsync(await db.AddUserAsync());
        var otherUser = await db.AddUserAsync();
        var b = await OpenTabAsync(otherUser);

        await b.RunAsync(() => b.Vault.ReloadAsync());
        events.NotifyChanged(otherUser, null);
        await Task.Delay(Settle);

        Assert.Equal(0, a.Changes);
    }

    [Fact]
    public async Task A_burst_of_changes_causes_one_reload()
    {
        var user = await db.AddUserAsync();
        var a = await OpenTabAsync(user);

        // Twenty changes heard at once, on several threads, as when ten files
        // land and other tabs save at the same moment.
        Parallel.For(0, 20, _ => events.NotifyChanged(user, null));
        await Task.Delay(Settle);

        Assert.Equal(1, a.Changes);
    }

    [Fact]
    public async Task A_change_heard_during_a_reload_is_not_lost()
    {
        var user = await db.AddUserAsync();
        var a = await OpenTabAsync(user);

        events.NotifyChanged(user, null);
        Assert.True(await a.WaitForChangeAsync());

        // The first reload has read the vault; this change came after it.
        await notes.CreateAsync(user, null, "Later");
        events.NotifyChanged(user, null);

        Assert.True(await a.WaitForChangeAsync());
        Assert.Contains(a.Vault.Notes, n => n.Title == "Later");
    }

    [Fact]
    public async Task Saving_a_notes_text_tells_the_other_tabs()
    {
        var user = await db.AddUserAsync();
        var a = await OpenTabAsync(user);
        var b = await OpenTabAsync(user);
        var aIndexChanges = 0;
        a.Vault.OnIndexChange += () => Interlocked.Increment(ref aIndexChanges);

        await a.RunAsync(() =>
        {
            a.Vault.NotifyIndexChanged();
            return Task.CompletedTask;
        });

        Assert.True(await b.WaitForChangeAsync());
        await Task.Delay(Settle);
        // Tab A redraws its tags and backlinks, but doesn't reload its tree.
        Assert.Equal(1, aIndexChanges);
        Assert.Equal(0, a.Changes);
    }

    [Fact]
    public async Task A_closed_tab_stops_listening()
    {
        var user = await db.AddUserAsync();
        var a = await OpenTabAsync(user);

        // Blazor disposes a tab's services when the tab closes. The tab's
        // thread keeps running here, so anything still delivered would show.
        a.Vault.Dispose();
        events.NotifyChanged(user, null);
        await Task.Delay(Settle);

        Assert.Equal(0, a.Changes);
        // The server-wide VaultEvents no longer holds on to it. (Read through
        // reflection: an event's list of handlers is private to its class.)
        var handlers = (Delegate?)typeof(VaultEvents)
            .GetField(nameof(VaultEvents.Changed), BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(events);
        Assert.DoesNotContain(handlers?.GetInvocationList() ?? [], h => ReferenceEquals(h.Target, a.Vault));
    }

    [Fact]
    public async Task Loading_reads_the_files_and_the_storage_used()
    {
        var user = await db.AddUserAsync();
        await store.CreateService(db).UploadAsync(user, null, "photo.png", new MemoryStream(new byte[1234]));

        var a = await OpenTabAsync(user);

        Assert.Equal("photo.png", Assert.Single(a.Vault.Files).Name);
        Assert.Equal(1234, a.Vault.Usage!.UsedBytes);
        Assert.Equal(1024L * 1024 * 1024, a.Vault.Usage.QuotaBytes);
    }

    // One browser tab: its own VaultState, signed in as the user, and its own
    // dispatcher thread. Counts how often OnChange is raised, and on which thread.
    private sealed class Tab : IDisposable
    {
        private readonly TabDispatcher dispatcher = new();
        private readonly SemaphoreSlim changed = new(0);
        private readonly ConcurrentQueue<int> changeThreads = new();

        public Tab(int userId, TestDatabase db, TestFileStorage store, VaultEvents events)
        {
            Vault = new VaultState(
                new CurrentUser(new SignedIn(userId)), new FolderService(db), new NoteService(db),
                store.CreateService(db), events, NullLogger<VaultState>.Instance);
        }

        public VaultState Vault { get; }
        public int ThreadId => dispatcher.ThreadId;
        public int Changes => changeThreads.Count;
        public IReadOnlyCollection<int> ChangeThreads => changeThreads;

        public void StartCounting() => Vault.OnChange += () =>
        {
            changeThreads.Enqueue(Environment.CurrentManagedThreadId);
            changed.Release();
        };

        public Task RunAsync(Func<Task> work) => dispatcher.RunAsync(work);

        public Task<bool> WaitForChangeAsync() => changed.WaitAsync(TimeSpan.FromSeconds(10));

        public void Dispose()
        {
            Vault.Dispose();
            dispatcher.Dispose();
        }
    }

    // One thread that runs whatever is posted to it, one piece at a time and in
    // order: a small stand-in for the dispatcher Blazor gives each tab. While a
    // piece runs, SynchronizationContext.Current is this, so an await inside it
    // comes back to this thread, as it does in Blazor.
    private sealed class TabDispatcher : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Work, object? State)> queue = new();
        private readonly Thread thread;

        public TabDispatcher()
        {
            thread = new Thread(() =>
            {
                SetSynchronizationContext(this);
                foreach (var (work, state) in queue.GetConsumingEnumerable())
                    work(state);
            })
            { IsBackground = true, Name = "Test tab" };
            thread.Start();
        }

        public int ThreadId => thread.ManagedThreadId;

        public override void Post(SendOrPostCallback work, object? state)
        {
            // Work posted after the tab has closed is dropped. (Adding to a
            // completed queue throws; it can complete between check and add.)
            try
            {
                queue.TryAdd((work, state));
            }
            catch (InvalidOperationException)
            {
            }
        }

        public override void Send(SendOrPostCallback work, object? state) =>
            throw new NotSupportedException("Tabs only take posted work.");

        // Runs the work on this thread and finishes when it has.
        public Task RunAsync(Func<Task> work)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(async _ =>
            {
                try
                {
                    await work();
                    done.SetResult();
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
            }, null);
            return done.Task;
        }

        public void Dispose()
        {
            if (!queue.IsAddingCompleted)
                queue.CompleteAdding();
        }
    }

    private sealed class SignedIn(int userId) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(
                new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "Test"))));
    }
}
