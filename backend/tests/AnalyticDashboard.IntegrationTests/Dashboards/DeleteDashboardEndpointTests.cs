using System.Net;

using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Dashboards;

public sealed class DeleteDashboardEndpointTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public DeleteDashboardEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task DeleteDashboard_ShouldAllowOnlyTheOwner_AndReturnNotFoundAfterDeletion()
    {
        var ownerId = Guid.NewGuid();
        var project = new Project(ownerId, "Project for dashboard deletion");
        var dashboard = new Dashboard(project.Id, project.OwnerId, "Dashboard to delete");

        await using (var scope = _fixture.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            context.AddRange(project, dashboard);
            await context.SaveChangesAsync(CancellationToken);
        }

        var url = $"/projects/{project.Id}/dashboards/{dashboard.Id}";

        using var foreignRequest = CreateDeleteRequest(url, Guid.NewGuid());
        using var foreignResponse = await _fixture.Client.SendAsync(
            foreignRequest,
            CancellationToken
        );
        Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);

        using var ownerRequest = CreateDeleteRequest(url, ownerId);
        using var ownerResponse = await _fixture.Client.SendAsync(
            ownerRequest,
            CancellationToken
        );
        Assert.Equal(HttpStatusCode.NoContent, ownerResponse.StatusCode);
        Assert.Empty(await ownerResponse.Content.ReadAsByteArrayAsync(CancellationToken));

        using var repeatedRequest = CreateDeleteRequest(url, ownerId);
        using var repeatedResponse = await _fixture.Client.SendAsync(
            repeatedRequest,
            CancellationToken
        );
        Assert.Equal(HttpStatusCode.NotFound, repeatedResponse.StatusCode);
    }

    private static HttpRequestMessage CreateDeleteRequest(string url, Guid userId)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, url);
        request.Headers.Add(TestAuthHandler.UserIdHeader, userId.ToString());
        return request;
    }
}
