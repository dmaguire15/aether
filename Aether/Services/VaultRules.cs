using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Aether.Services;

// Thrown when a request breaks one of the vault's rules: a name that's taken,
// a folder moved into itself, and so on. The message is written for the user
// and is safe to show as-is.
public sealed class VaultRuleException(string message) : Exception(message);

public static class VaultName
{
    // Short enough to leave room for ".md" when notes become real files on disk.
    public const int MaxLength = 200;

    // Not allowed in Windows file names. Enforced now so that every folder and
    // note can later be written to disk under its own name.
    private static readonly char[] Forbidden = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];

    // Returns the tidied name, or throws if it can't be used. "kind" is the word
    // used in the message: "folder", "note" or "file".
    public static string Clean(string? name, string kind)
    {
        var cleaned = (name ?? "").Trim();

        if (cleaned.Length == 0)
            throw new VaultRuleException($"A {kind} needs a name.");
        if (cleaned.Length > MaxLength)
            throw new VaultRuleException($"That name is too long. Keep it under {MaxLength} characters.");
        if (cleaned.IndexOfAny(Forbidden) >= 0 || cleaned.Any(char.IsControl))
            throw new VaultRuleException("Names can't contain any of these: \\ / : * ? \" < > |");
        if (cleaned.EndsWith('.'))
            throw new VaultRuleException("Names can't end with a full stop.");

        return cleaned;
    }

    public static bool IsTaken(string name, IEnumerable<string> taken) =>
        taken.Contains(name, StringComparer.OrdinalIgnoreCase);

    // "Untitled", then "Untitled 2", "Untitled 3"... whichever is free first.
    public static string Unique(string baseName, IReadOnlyCollection<string> taken)
    {
        if (!IsTaken(baseName, taken))
            return baseName;

        for (var number = 2; ; number++)
        {
            var candidate = $"{baseName} {number}";
            if (!IsTaken(candidate, taken))
                return candidate;
        }
    }

    // Unique for file names: "photo.jpg", then "photo 2.jpg", "photo 3.jpg"...
    // The number goes before the extension, so the file still opens with the
    // right program.
    public static string UniqueFileName(string name, IReadOnlyCollection<string> taken)
    {
        if (!IsTaken(name, taken))
            return name;

        var (stem, extension) = SplitExtension(name);
        for (var number = 2; ; number++)
        {
            var candidate = $"{stem} {number}{extension}";
            if (!IsTaken(candidate, taken))
                return candidate;
        }
    }

    // "photo.jpg" → ("photo", ".jpg"); "archive.tar.gz" → ("archive.tar", ".gz");
    // "README" → ("README", ""). A dot at the very start isn't an extension:
    // ".gitignore" → (".gitignore", "").
    public static (string Stem, string Extension) SplitExtension(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? (name, "") : (name[..dot], name[dot..]);
    }
}

internal static class VaultDb
{
    // The services check for a taken name before saving. The database's unique
    // index is the backstop for two requests arriving at the same instant; this
    // turns its error into the same friendly message.
    public static async Task SaveAsync(DbContext context, string nameTakenMessage)
    {
        try
        {
            await context.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new VaultRuleException(nameTakenMessage);
        }
    }

    // Ids of a folder and every folder beneath it, from a flat list of (id, parent) pairs.
    public static HashSet<int> WithDescendants(int rootId, IEnumerable<(int Id, int? ParentId)> folders)
    {
        var children = folders
            .Where(f => f.ParentId is not null)
            .ToLookup(f => f.ParentId!.Value, f => f.Id);

        var found = new HashSet<int> { rootId };
        var queue = new Queue<int>([rootId]);
        while (queue.TryDequeue(out var id))
        {
            foreach (var child in children[id])
            {
                if (found.Add(child))
                    queue.Enqueue(child);
            }
        }
        return found;
    }
}
