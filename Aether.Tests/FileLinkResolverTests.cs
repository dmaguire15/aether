using Aether.Models;
using Aether.Services;

namespace Aether.Tests;

// Which file an ![[name]] means.
public class FileLinkResolverTests
{
    private static FileSummary File(int? folderId, string name) =>
        new(Guid.NewGuid(), folderId, name, "image/png", 1);

    [Fact]
    public void Names_match_ignoring_case_and_surrounding_spaces()
    {
        var photo = File(null, "Photo.png");
        var resolve = FileLinkResolver.Create([photo], null);

        Assert.Equal(photo, resolve("Photo.png"));
        Assert.Equal(photo, resolve("photo.PNG"));
        Assert.Equal(photo, resolve("  photo.png "));
    }

    [Fact]
    public void No_match_gives_null()
    {
        var resolve = FileLinkResolver.Create([File(null, "photo.png")], null);

        Assert.Null(resolve("photo"));
        Assert.Null(resolve("photo.jpg"));
        Assert.Null(FileLinkResolver.Create([], null)("photo.png"));
    }

    [Fact]
    public void A_file_in_the_same_folder_wins()
    {
        var inTen = File(10, "map.png");
        var inTwenty = File(20, "map.png");
        var top = File(null, "map.png");
        FileSummary[] files = [inTen, inTwenty, top];

        Assert.Equal(inTen, FileLinkResolver.Create(files, 10)("map.png"));
        Assert.Equal(inTwenty, FileLinkResolver.Create(files, 20)("map.png"));
        Assert.Equal(top, FileLinkResolver.Create(files, null)("map.png"));
    }

    [Fact]
    public void Otherwise_the_top_level_then_the_lowest_folder_id_wins()
    {
        var inThirty = File(30, "map.png");
        var inTen = File(10, "map.png");
        var top = File(null, "map.png");

        Assert.Equal(top, FileLinkResolver.Create([inThirty, inTen, top], 99)("map.png"));
        Assert.Equal(inTen, FileLinkResolver.Create([inThirty, inTen], 99)("map.png"));
        Assert.Equal(inTen, FileLinkResolver.Create([inTen, inThirty], 99)("map.png"));
    }
}
