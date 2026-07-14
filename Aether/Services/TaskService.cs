using Aether.Data;
using Microsoft.EntityFrameworkCore;

namespace Aether.Services;

// The only class that touches the database. Components call these methods and
// never see a DbContext. Each method creates its own short-lived context from
// the factory — required in Blazor Server, where one "scope" lives as long as
// the user's circuit and a shared DbContext would be reused across operations.
public class TaskService(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<List<TaskItem>> GetTasksAsync(int userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Tasks
            .AsNoTracking()
            .Where(t => t.UserId == userId)
            .OrderByDescending(t => t.CreatedAtUtc)
            .ThenByDescending(t => t.Id)
            .ToListAsync();
    }

    public async Task CreateTaskAsync(int userId, string title, string description)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        db.Tasks.Add(new TaskItem
        {
            UserId = userId,
            Title = title,
            Description = description,
            CreatedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    public async Task UpdateTitleAsync(int taskId, string title)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var task = await db.Tasks.FindAsync(taskId);
        if (task is null) return;

        task.Title = title;
        await db.SaveChangesAsync();
    }

    public async Task UpdateDescriptionAsync(int taskId, string description)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var task = await db.Tasks.FindAsync(taskId);
        if (task is null) return;

        task.Description = description;
        await db.SaveChangesAsync();
    }

    public async Task ToggleCompletionAsync(int taskId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var task = await db.Tasks.FindAsync(taskId);
        if (task is null) return;

        task.CompletedAtUtc = task.CompletedAtUtc is null ? DateTime.UtcNow : null;
        await db.SaveChangesAsync();
    }

    public async Task DeleteTaskAsync(int taskId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var task = await db.Tasks.FindAsync(taskId);
        if (task is null) return;

        db.Tasks.Remove(task);
        await db.SaveChangesAsync();
    }
}
