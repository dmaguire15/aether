namespace Aether.Services;

// Tells every open tab (and anything else that is listening) that a user's
// vault has changed. There is one of these for the whole server, unlike
// VaultState, which exists once per browser tab. That is what lets a change
// made in one tab, or through the API by the phone app, reach the other tabs.
//
// Whoever changes something calls NotifyChanged with the owner's user id.
// Listeners compare the user id with their own and ignore everyone else's.
//
// "source" is whoever raised the event, so that a listener can skip the
// changes it made itself. It is null when the change came through the API.
//
// Handlers run on the thread of whoever made the change, not on a tab's own
// thread. A Blazor component or a per-tab service must hop back with
// InvokeAsync before touching its state.
public sealed class VaultEvents(ILogger<VaultEvents> logger)
{
    public event Action<int, object?>? Changed;

    public void NotifyChanged(int userId, object? source = null)
    {
        var handlers = Changed;
        if (handlers is null) return;

        // One listener failing (a tab that is closing, say) must not stop the
        // others hearing about the change, or fail the save that caused it.
        foreach (var handler in handlers.GetInvocationList().Cast<Action<int, object?>>())
        {
            try
            {
                handler(userId, source);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "A listener failed while handling a vault change for user {UserId}.", userId);
            }
        }
    }
}
