using Aether.Services;

namespace Aether.Tests;

public sealed class LocalUrlTests
{
    [Theory]
    [InlineData("/", "/")]
    [InlineData("/folder/3", "/folder/3")]
    [InlineData("/folder/3?tab=notes", "/folder/3?tab=notes")]
    public void Paths_on_this_site_are_kept(string url, string expected) =>
        Assert.Equal(expected, LocalUrl.OrHome(url));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://evil.example")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("folder/3")]
    public void Anything_else_goes_home(string? url) =>
        Assert.Equal("/", LocalUrl.OrHome(url));
}
