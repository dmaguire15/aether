using System.ComponentModel.DataAnnotations.Schema;

namespace Aether.Models;


[Table("folders")]
public class Folder
{
    [Column("id")] 
    public int Id { get; set; }
    [Column("parent_id")]
    public int? ParentId { get; set; }
    [Column("user_id")]
    public int UserId { get; set; } = 0;
    [Column("name")]
    public string Name { get; set; } = string.Empty;
    [Column("created_at")]
    public DateTime CreatedAt { get; set; }
}
