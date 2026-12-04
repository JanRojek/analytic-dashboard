using Microsoft.EntityFrameworkCore;

namespace AnalyticDashboard.Infrastructure.Data;

internal static class OwnerAdvisoryLock
{
    private const long KeySeed = 0x415045524F574E52;

    public static Task AcquireAsync(
        AppDbContext dbContext,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        EnsureTransaction(dbContext);

        return dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended({ownerId}::text, {KeySeed}));
            """, cancellationToken);
    }

    public static async Task<bool> TryAcquireAsync(
        AppDbContext dbContext,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        EnsureTransaction(dbContext);

        var acquired = await dbContext.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_xact_lock(hashtextextended({ownerId}::text, {KeySeed})) AS "Value"
            """).ToListAsync(cancellationToken);

        return acquired.Single();
    }

    private static void EnsureTransaction(AppDbContext dbContext)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("An owner advisory lock requires an active transaction.");
        }
    }
}
