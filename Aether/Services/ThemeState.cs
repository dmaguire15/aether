namespace Aether.Services;

// Per-circuit (per-user-session) UI state. Registered as scoped in Program.cs.
// Theme resets on a full page reload; persisting it needs browser storage (later).
public class ThemeState
{
    public bool IsDark { get; private set; } = true;

    public event Action? OnChange;

    public void Toggle()
    {
        IsDark = !IsDark;
        OnChange?.Invoke();
    }
}
