using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aether.Models;

[Table("notes")]
public class Note
{
    [Column("id")]
    public int Id { get; set; }

    [Column("user_id")]
    public int UserId { get; set; }

    // Null = at the top level of the vault.
    [Column("folder_id")]
    public int? FolderId { get; set; }

    [Column("title"), MaxLength(255)]
    public string Title { get; set; } = string.Empty;

    // The markdown text.
    [Column("content")]
    public string Content { get; set; } = string.Empty;

    [Column("created_at")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at")]
    public DateTime UpdatedAt { get; set; }

    // Null = live. A value = in the trash since that moment.
    [Column("deleted_at")]
    public DateTime? DeletedAt { get; set; }

    // See Folder.RowVersion.
    [Column("row_version"), Timestamp]
    public byte[] RowVersion { get; set; } = [];
}
