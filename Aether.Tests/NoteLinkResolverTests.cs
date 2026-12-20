using Aether.Models;
using Aether.Services;

namespace Aether.Tests;

// Which note a [[Title]] means.
public class NoteLinkResolverTests
{
    [Fact]
    public void Titles_match_ignoring_case()
    {
        var resolve = NoteLinkResolver.Create([new NoteSummary(1, null, "Budget")], null);

        Assert.Equal(1, resolve("Budget"));
        Assert.Equal(1, resolve("budget"));
        Assert.Equal(1, resolve("BUDGET"));
    }

    [Fact]
    public void No_match_gives_null()
    {
        var resolve = NoteLinkResolver.Create([new NoteSummary(1, null, "Budget")], null);

        Assert.Null(resolve("Budgets"));
        Assert.Null(resolve("Bud"));
        Assert.Null(NoteLinkResolver.Create([], null)("Budget"));
    }

    [Fact]
    public void A_note_in_the_same_folder_wins()
    {
        NoteSummary[] notes =
        [
            new(1, 10, "Plan"),
            new(2, 20, "Plan"),
            new(3, null, "Plan"),
        ];

        Assert.Equal(1, NoteLinkResolver.Create(notes, 10)("Plan"));
        Assert.Equal(2, NoteLinkResolver.Create(notes, 20)("plan"));
        Assert.Equal(3, NoteLinkResolver.Create(notes, null)("Plan"));
    }

    [Fact]
    public void Otherwise_the_lowest_id_wins()
    {
        NoteSummary[] notes =
        [
            new(5, 10, "Plan"),
            new(2, 20, "Plan"),
            new(9, 30, "Plan"),
        ];

        Assert.Equal(2, NoteLinkResolver.Create(notes, 99)("Plan"));
        Assert.Equal(2, NoteLinkResolver.Create(notes, null)("Plan"));
    }
}
