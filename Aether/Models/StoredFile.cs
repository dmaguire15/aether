using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aether.Models;

// An uploaded file: a photo, a PDF, anything. This row is only its details;
// the bytes are in file storage (IFileStorage) under StorageKey.
//
// Called StoredFile rather than File so it doesn't collide with System.IO.File.
[Table("files")]
public class StoredFile
{
    // A GUID we pick ourselves (DatabaseGenerated None) rather than a number the
    // database hands out: the bytes are saved under it before the row exists,
    // and one id can't be guessed from another.
    [Column("id"), DatabaseGenerated(DatabaseGeneratedOption.None)]
    public Guid Id { get; set; }

    [Column("user_id")]
    public int UserId { get; set; }

    // Null = at the top level of the vault.
    [Column("folder_id")]
    public int? FolderId { get; set; }

    // The name shown in the vault, extension included: "Receipt 2026.pdf".
    [Column("name"), MaxLength(255)]
    public string Name { get; set; } = string.Empty;

    // Decided by the server from the name the file was uploaded with, never
    // taken from the client. Renaming doesn't change it.
    [Column("mime_type"), MaxLength(100)]
    public string MimeType { get; set; } = string.Empty;

    // Counted by the server while the bytes were stored.
    [Column("size_bytes")]
    public long SizeBytes { get; set; }

    // Where IFileStorage keeps the bytes: "{userId}/{id}". Opaque to everything
    // else, and never a URL or a path, so the storage can move (local folder,
    // Azure) without touching the database. Nothing about the folder or the name
    // is in it, so renames and moves never touch storage.
    [Column("storage_key"), MaxLength(400)]
    public string StorageKey { get; set; } = string.Empty;

    [Column("created_at")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at")]
    public DateTime UpdatedAt { get; set; }

    // Null = live. A value = in the trash since that moment. A trashed file
    // keeps its bytes (and still counts against the quota) until it is purged.
    [Column("deleted_at")]
    public DateTime? DeletedAt { get; set; }

    // See Folder.RowVersion.
    [Column("row_version"), Timestamp]
    public byte[] RowVersion { get; set; } = [];
}
