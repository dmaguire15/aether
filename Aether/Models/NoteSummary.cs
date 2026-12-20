namespace Aether.Models;

// A note without its text: what the sidebar needs to list it.
public sealed record NoteSummary(int Id, int? FolderId, string Title);
