using JobHunter.Application.Abstractions;
using JobHunter.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace JobHunter.Application.Notifications;

/// <summary>Reading and clearing a user's own notifications. Every call is scoped to that user.</summary>
public class NotificationService(IAppDbContext db)
{
    public Task<int> UnreadCountAsync(string userId, CancellationToken ct = default) =>
        db.Notifications.CountAsync(n => n.UserId == userId && !n.IsRead, ct);

    public Task<List<Notification>> ListAsync(string userId, int take = 50, CancellationToken ct = default) =>
        db.Notifications.AsNoTracking().Where(n => n.UserId == userId)
            .OrderBy(n => n.IsRead).ThenByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
            .Take(Math.Clamp(take, 1, 200)).ToListAsync(ct);

    /// <summary>Marks one notification read and returns it, or null if it is not this user's.</summary>
    public async Task<Notification?> MarkReadAsync(string userId, int id, CancellationToken ct = default)
    {
        var n = await db.Notifications.FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (n is null) return null;
        if (!n.IsRead) { n.IsRead = true; await db.SaveChangesAsync(ct); }
        return n;
    }

    public async Task<int> MarkAllReadAsync(string userId, CancellationToken ct = default)
    {
        var unread = await db.Notifications.Where(n => n.UserId == userId && !n.IsRead).ToListAsync(ct);
        foreach (var n in unread) n.IsRead = true;
        if (unread.Count > 0) await db.SaveChangesAsync(ct);
        return unread.Count;
    }
}
