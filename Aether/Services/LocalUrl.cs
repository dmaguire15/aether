namespace Aether.Services;

public static class LocalUrl
{
    // After signing in we send the user back to the page they asked for. That
    // address arrives in the query string, so anyone can put anything in it.
    // Only accept a path on this site; otherwise go to the home page.
    public static string OrHome(string? url)
    {
        var isLocal = !string.IsNullOrEmpty(url)
            && url[0] == '/'
            && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));

        return isLocal ? url! : "/";
    }
}
