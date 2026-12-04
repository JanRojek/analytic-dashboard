using Microsoft.Extensions.DependencyInjection;

using Swashbuckle.AspNetCore.Swagger;

namespace AnalyticDashboard.IntegrationTests.Api;

public sealed class AccountResourceOpenApiTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    public AccountResourceOpenApiTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void OpenApi_ShouldExposeAccountResourcePathsAndSchemas()
    {
        using var scope = _fixture.Services.CreateScope();
        var swagger = scope.ServiceProvider.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");

        Assert.DoesNotContain(swagger.Paths.Keys, path => path.StartsWith("/projects", StringComparison.Ordinal));
        Assert.Contains("/datasets", swagger.Paths.Keys);
        Assert.Contains("/datasets/{datasetId}", swagger.Paths.Keys);
        Assert.Contains("/datasets/import-sessions/{sessionId}", swagger.Paths.Keys);
        Assert.Contains("/dashboards", swagger.Paths.Keys);
        Assert.Contains("/dashboards/{dashboardId}/editor-state", swagger.Paths.Keys);
        Assert.Contains("/dashboards/{dashboardId}/widgets/{widgetId}/data", swagger.Paths.Keys);

        var schemas = swagger.Components?.Schemas;
        Assert.NotNull(schemas);
        Assert.DoesNotContain("projectId", schemas["GetDashboardByIdResponse"].Properties!.Keys);
        Assert.DoesNotContain("projectId", schemas["GetDashboardsResponseItem"].Properties!.Keys);
    }
}
