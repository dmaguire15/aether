namespace Aether.Api;

// The "Api" section of appsettings.json: how long an app stays signed in, and
// how often the sign-in endpoints may be called. The defaults here are the
// same as the ones written there, so a missing section still works.
public sealed class ApiOptions
{
    public const string SectionName = "Api";

    // How long an access token works. When it runs out the app swaps its
    // refresh token for a new pair, without asking for the password.
    public int AccessTokenMinutes { get; set; } = 60;

    // How long a refresh token works. An app opened at least this often never
    // has to ask for the password again (until the password changes).
    public int RefreshTokenDays { get; set; } = 30;

    public AuthRateLimitOptions AuthRateLimit { get; set; } = new();
}

// How many sign-in and refresh requests one network address may make in each
// window, together. Generous for a person with a phone (who signs in once and
// refreshes once an hour), tight for a script guessing passwords. Lockout
// (5 wrong passwords lock the account for 5 minutes) is the second line.
public sealed class AuthRateLimitOptions
{
    public int PermitLimit { get; set; } = 20;

    public int WindowSeconds { get; set; } = 60;
}
