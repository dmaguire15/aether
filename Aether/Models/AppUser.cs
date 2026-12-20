using Microsoft.AspNetCore.Identity;

namespace Aether.Models;

// The account. IdentityUser<int> supplies the email, password hash, lockout
// counters and so on; <int> makes the primary key an int, so user_id columns
// elsewhere stay plain ints.
public class AppUser : IdentityUser<int>
{
    public DateTime CreatedAt { get; set; }
}
