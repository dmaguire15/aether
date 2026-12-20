using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aether.Models;

[Table("folders")]
public class Folder
{
    [Column("id")]
    public int Id { get; set; }

    [Column("user_id")]
    public int UserId { get; set; }

    // Null = at the top level of the vault.
    [Column("parent_id")]
    public int? ParentId { get; set; }

    [Column("name"), MaxLength(255)]
    public string Name { get; set; } = string.Empty;

    [Column("created_at")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at")]
    public DateTime UpdatedAt { get; set; }

    // Null = live. A value = in the trash since that moment.
    [Column("deleted_at")]
    public DateTime? DeletedAt { get; set; }

    // SQL Server changes this on every update. EF Core puts it in the WHERE
    // clause of each UPDATE, so saving a stale copy fails instead of overwriting.
    [Column("row_version"), Timestamp]
    public byte[] RowVersion { get; set; } = [];
}
