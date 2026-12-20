using Aether.Data;
using Aether.Models;
using Microsoft.EntityFrameworkCore;

namespace Aether.Services;

// One dot in the graph: a live note.
public sealed record GraphNode(int Id, string Title, int? FolderId);

// One line in the graph: SourceId's text links to TargetId.
public sealed record GraphEdge(int SourceId, int TargetId);

// Nodes in title order; edges ordered by source, then target.
public sealed record VaultGraph(List<GraphNode> Nodes, List<GraphEdge> Edges);

// Backlinks and the graph, from the note_links index.
//
// A link row holds the title as written, so which note it points at is worked
// out here, with NoteLinkResolver: the same rule the preview uses. That needs
// every title in the vault, so both methods load the user's note summaries and
// link rows (never the text) and resolve them in memory. Vaults are small enough.
public class LinkService(IDbContextFactory<AppDbContext> factory)
{
    // The user's live notes containing a [[link]] that resolves to this note,
    // in title order. A note linking to itself doesn't count.
    public async Task<List<NoteSummary>> GetBacklinksAsync(int userId, int noteId)
    {
        var (notes, links) = await LoadAsync(userId);
        var sources = ResolveLinks(notes, links)
            .Where(edge => edge.TargetId == noteId)
            .Select(edge => edge.SourceId)
            .ToHashSet();
        return notes.Where(n => sources.Contains(n.Id)).ToList();
    }

    // Every live note, and every link between two different live notes. Links
    // to titles that match no note draw nothing.
    public async Task<VaultGraph> GetGraphAsync(int userId)
    {
        var (notes, links) = await LoadAsync(userId);
        var nodes = notes.Select(n => new GraphNode(n.Id, n.Title, n.FolderId)).ToList();
        var edges = ResolveLinks(notes, links)
            .OrderBy(edge => edge.SourceId).ThenBy(edge => edge.TargetId)
            .ToList();
        return new VaultGraph(nodes, edges);
    }

    // The user's live notes (in title order) and the links written in them. The
    // filter in AppDbContext leaves out links written in trashed notes.
    private async Task<(List<NoteSummary> Notes, List<(int SourceId, string Target)> Links)> LoadAsync(int userId)
    {
        await using var context = await factory.CreateDbContextAsync();
        var notes = await context.Notes
            .Where(n => n.UserId == userId)
            .OrderBy(n => n.Title).ThenBy(n => n.Id)
            .Select(n => new NoteSummary(n.Id, n.FolderId, n.Title))
            .ToListAsync();
        var links = await context.NoteLinks
            .Where(l => l.SourceNote.UserId == userId)
            .Select(l => new { l.SourceNoteId, l.TargetTitle })
            .ToListAsync();
        return (notes, links.Select(l => (l.SourceNoteId, l.TargetTitle)).ToList());
    }

    // Each link resolved from the folder of the note it is written in. A link
    // that matches no note, or points back at its own note, is dropped, and two
    // links between the same pair of notes count once.
    private static HashSet<GraphEdge> ResolveLinks(List<NoteSummary> notes, List<(int SourceId, string Target)> links)
    {
        var byTitle = NoteLinkResolver.ByTitle(notes);
        var byId = notes.ToDictionary(n => n.Id);
        var edges = new HashSet<GraphEdge>();

        foreach (var (sourceId, target) in links)
        {
            // A note trashed or restored between the two queries above.
            if (!byId.TryGetValue(sourceId, out var source))
                continue;

            var targetId = NoteLinkResolver.Resolve(byTitle, target, source.FolderId);
            if (targetId is int id && id != sourceId)
                edges.Add(new GraphEdge(sourceId, id));
        }
        return edges;
    }
}
