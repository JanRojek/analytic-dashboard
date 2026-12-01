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

    public Task<ImportSession?> GetByIdAndProjectOwnerAsync(
        Guid sessionId,
        Guid projectId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return _dbContext.ImportSessions
            .SingleOrDefaultAsync(session =>
                session.Id == sessionId
                && session.ProjectId == projectId
                && _dbContext.Projects.Any(project =>
                    project.Id == session.ProjectId
                    && project.OwnerId == ownerId),
                cancellationToken
            );
    }
}
