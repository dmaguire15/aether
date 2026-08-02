using System.ComponentModel.DataAnnotations.Schema;

namespace Aether.Models
{
    [Table("users")]
    public class User
    {
        [Column("id")]
        public int Id { get; set; }
        [Column("usernname")]
        public string Username { get; set; } = string.Empty;
        [Column("role")]
        public string? Role { get; set; }
        [Column("created_at")]
        public DateTime CreatedAt { get; set; }
    }
}
