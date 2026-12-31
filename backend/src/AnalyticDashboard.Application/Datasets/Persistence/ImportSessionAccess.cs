using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.Persistence;

public sealed record ImportSessionAccess(long Revision, ImportSessionStatus Status, DateTime ExpiresAtUtc);
