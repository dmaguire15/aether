using Aether.Services;
using Microsoft.JSInterop;

namespace Aether.Components.Vault;

// Keeps the note view (Edit, Split or Preview) in the browser's localStorage,
// a small key/value store each browser keeps per site, so the choice survives
// a reload or a new tab on the same device.
//
// VaultLayout reads it while "Loading…" is still showing, before any note is
// drawn, so a note never appears in the wrong view first. NoteEditor writes it
// whenever the user picks a view.
//
// IJSRuntime can call a browser function by its dotted name: here
// window.localStorage.getItem and setItem. Nothing to load, no .js file.
public static class EditorModeStore
{
    private const string Key = "aether.editorMode";

    // Puts the saved choice into the vault state, if there is one. Anything
    // unexpected (nothing saved, a value from some other version, storage
    // switched off in the browser) leaves the default, Edit.
    public static async Task LoadAsync(IJSRuntime js, VaultState vault)
    {
        try
        {
            var saved = await js.InvokeAsync<string?>("localStorage.getItem", Key);
            if (Enum.TryParse<EditorMode>(saved, ignoreCase: true, out var mode) && Enum.IsDefined(mode))
                vault.EditorMode = mode;
        }
        catch (JSException)
        {
            // Storage is blocked in this browser. The default will do.
        }
        catch (JSDisconnectedException)
        {
            // The tab was closed while starting.
        }
    }

    public static async Task SaveAsync(IJSRuntime js, EditorMode mode)
    {
        try
        {
            await js.InvokeVoidAsync("localStorage.setItem", Key, mode.ToString());
        }
        catch (JSException)
        {
            // Storage is blocked or full. The choice still lasts for this tab.
        }
        catch (JSDisconnectedException)
        {
            // The tab is gone.
        }
    }
}
