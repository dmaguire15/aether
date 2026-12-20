using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aether.Models;

// One #tag found in a note's text. The rows are an index, rebuilt from the
// text every time the note is saved (see NoteIndex); the text is the truth.
[Table("note_tags")]
public class NoteTag
{
    // Longer tags are not treated as tags at all (see WikiLinksAndTags.cs).
    public const int MaxLength = 100;

    [Column("note_id")]
    public int NoteId { get; set; }

    // Lower case and without the '#': "project/alpha".
    [Column("tag"), MaxLength(MaxLength)]
    public string Tag { get; set; } = string.Empty;

    // The note the tag is in. It exists so AppDbContext can hide the rows of
    // trashed notes with a query filter; services don't need to load it.
    public Note Note { get; set; } = null!;
}
