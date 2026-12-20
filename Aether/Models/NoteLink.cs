using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aether.Models;

// One [[wiki link]] found in a note's text. Like NoteTag, an index rebuilt
// from the text on every save.
//
// It stores the title as written, not the id of the note it points at. Which
// note that is gets worked out when someone asks (NoteLinkResolver), so a link
// to a note that doesn't exist yet starts working the moment the note is
// created, and renames and restores need no rows rewritten.
[Table("note_links")]
public class NoteLink
{
    // Longer targets are skipped: no note title can be that long anyway.
    public const int MaxLength = 255;

    // The note the link is written in.
    [Column("source_note_id")]
    public int SourceNoteId { get; set; }

    // Trimmed, in the casing it was written: "Shopping list".
    [Column("target_title"), MaxLength(MaxLength)]
    public string TargetTitle { get; set; } = string.Empty;

    // See NoteTag.Note.
    public Note SourceNote { get; set; } = null!;
}
