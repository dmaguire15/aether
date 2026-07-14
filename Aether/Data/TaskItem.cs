using System.ComponentModel.DataAnnotations;

namespace Aether.Data;

public class TaskItem
{
    public int Id { get; set; }

    // Every task belongs to a user from day one, even though auth doesn't exist yet.
    public int UserId { get; set; }

    [MaxLength(200)]
    public string Title { get; set; } = "";

    public string Description { get; set; } = "";

    // Stored in UTC; convert with ToLocalTime() only when displaying.
    public DateTime CreatedAtUtc { get; set; }

    // Null = incomplete. Set to the completion moment when the task is done.
    public DateTime? CompletedAtUtc { get; set; }

    public bool IsComplete => CompletedAtUtc is not null;
}
