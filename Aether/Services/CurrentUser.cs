using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace Aether.Services;

// Answers "who is signed in?" for Blazor components. Pages pass the id on to
// the data services, which never work it out for themselves.
public class CurrentUser(AuthenticationStateProvider authentication)
{
    public async Task<int> GetIdAsync()
    {
        var state = await authentication.GetAuthenticationStateAsync();
        var id = state.User.FindFirstValue(ClaimTypes.NameIdentifier);

        return int.TryParse(id, out var userId)
            ? userId
            : throw new InvalidOperationException("No user is signed in.");
    }
}
