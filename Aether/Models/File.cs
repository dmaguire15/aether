using System.ComponentModel.DataAnnotations.Schema;

namespace Aether.Models
{
    [Table("files")]
    public class File
    {
        [Column("id")]
        public int Id { get; set; }

        [Column("folder_id")]
        public int FolderId { get; set; }
        [Column("path")]
        public string Path { get; set; } = string.Empty;
        [Column("filename")]
        public string FileName { get; set; } = string.Empty;
        [Column("created_at")]
        public DateTime CreatedAt { get; set; }
        [Column("updated_at")]
        public DateTime UpdatedAt { get; set; }
    }
}