using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Dashboards;

public sealed class GetDashboardByIdEndpointTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public GetDashboardByIdEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    private static HttpRequestMessage CreateGetRequest(
        Guid dashboardId,
        Guid? userId = null)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/dashboards/{dashboardId}"
        );

        if (userId.HasValue)
        {
            request.Headers.Add(
                TestAuthHandler.UserIdHeader,
                userId.Value.ToString()
            );
        }

        return request;
    }

    private async Task AddDashboardAsync(
        Dashboard dashboard)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();

        var dbContext = scope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        dbContext.Dashboards.Add(dashboard);

        await dbContext.SaveChangesAsync(CancellationToken);
        await dbContext.Entry(dashboard).ReloadAsync(CancellationToken);
    }

    [Fact]
    public async Task GetDashboardById_ShouldReturnAllDashboardFields()
    {
        var ownerId = Guid.NewGuid();
        var resourceOwnerId = ownerId;
        var dashboard = new Dashboard(resourceOwnerId, "Dashboard details");
        dashboard.AdvanceRevision();
        await AddDashboardAsync(dashboard);

        using var request = CreateGetRequest(dashboard.Id, ownerId);
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        Assert.Equal(4, body.EnumerateObject().Count());
        Assert.Equal(dashboard.Id, body.GetProperty("id").GetGuid());
        Assert.Equal(dashboard.Name, body.GetProperty("name").GetString());
        Assert.Equal(dashboard.Revision, body.GetProperty("revision").GetInt64());
        Assert.Equal(dashboard.CreatedAtUtc, body.GetProperty("createdAtUtc").GetDateTime());
    }

    [Fact]
    public async Task GetDashboardById_ShouldReturnNotFound_WhenDashboardBelongsToDifferentUser()
    {
        var resourceOwnerId = TestAuthHandler.User2Id;

        var dashboard = new Dashboard(
            resourceOwnerId,
            "User2 dashboard"
        );

        await AddDashboardAsync(
            dashboard
        );

        using var request = CreateGetRequest(
            dashboard.Id,
            TestAuthHandler.User1Id
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(
            HttpStatusCode.NotFound,
            response.StatusCode
        );
    }
}
