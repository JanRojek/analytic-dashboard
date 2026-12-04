using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;

namespace AnalyticDashboard.Infrastructure.Repositories;

public sealed class ImportSessionRepository : IImportSessionRepository
{
    private readonly AppDbContext _dbContext;

    public ImportSessionRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public void Add(ImportSession session)
    {
        _dbContext.ImportSessions.Add(session);
    }

    public Task<ImportSession?> GetByIdAndOwnerAsync(
        Guid sessionId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return _dbContext.ImportSessions
            .SingleOrDefaultAsync(session =>
                session.Id == sessionId
                && session.OwnerId == ownerId,
                cancellationToken
            );
    }
}
