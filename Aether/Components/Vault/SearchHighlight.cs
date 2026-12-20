using System.Globalization;

namespace Aether.Components.Vault;

// Cuts a piece of text into the parts that match a search word and the parts
// in between, so SidebarSearch can wrap the matches in <mark>.
//
// It hands back plain pieces of text, never HTML. Razor writes each piece as
// text (escaping < and & itself), so a note title like "<b>hi</b>" shows up as
// exactly that and can't turn into markup.
public static class SearchHighlight
{
    public readonly record struct Part(string Text, bool IsMatch);

    // Upper and lower case, full-width and half-width letters count as the
    // same, as they do in the search itself (SearchService).
    private const CompareOptions Options =
        CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

    // The words of a query, as SearchService splits it: at whitespace.
    public static string[] Words(string query) =>
        query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    public static List<Part> Split(string text, IReadOnlyCollection<string> words)
    {
        var parts = new List<Part>();
        var compare = CultureInfo.InvariantCulture.CompareInfo;
        var position = 0;

        while (position < text.Length)
        {
            // The next place any word appears, and how long the match is there.
            // At the same place the longer match wins, so "note" beats "no".
            var bestAt = -1;
            var bestLength = 0;
            foreach (var word in words)
            {
                // Searches the rest of the text, so "at" counts from position.
                var at = compare.IndexOf(text.AsSpan(position), word, Options, out var length);
                if (at < 0 || length == 0)
                    continue;
                at += position;
                if (bestAt < 0 || at < bestAt || (at == bestAt && length > bestLength))
                {
                    bestAt = at;
                    bestLength = length;
                }
            }

            if (bestAt < 0)
                break;

            if (bestAt > position)
                parts.Add(new Part(text[position..bestAt], false));
            parts.Add(new Part(text.Substring(bestAt, bestLength), true));
            position = bestAt + bestLength;
        }

        if (position < text.Length)
            parts.Add(new Part(text[position..], false));
        return parts;
    }
}
