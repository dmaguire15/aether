namespace Aether.Models;

public record Folder(int Id, string Name);

// Hardcoded stand-in until the real database is wired up. Static so both pages
// read the same list without any storage or service layer behind them.
public static class SampleFolders
{
    public static readonly List<Folder> All =
    [
        new(1, "Work"),
        new(2, "Personal"),
        new(3, "Ideas"),
    ];
}
