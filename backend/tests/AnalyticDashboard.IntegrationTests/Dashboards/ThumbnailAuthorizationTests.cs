using System.Net;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Dashboards;

public sealed class ThumbnailAuthorizationTests
{
    [Fact]
    public async Task ConditionalReadAndUploadRequireASessionBeforeAccessingStorage()
    {
        await using var application = new CustomWebApplicationFactory(
            "Host=localhost;Database=unused;Username=unused", useTestAuthentication: false);
        await using var factory = application.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddDataProtection().UseEphemeralDataProtectionProvider()));
        using var client = factory.CreateClient();
        var path = $"/dashboards/{Guid.NewGuid()}/thumbnail";
        var publication = Guid.NewGuid();
        using var read = new HttpRequestMessage(HttpMethod.Get, $"{path}?publicationId={publication}");
        read.Headers.IfNoneMatch.ParseAdd($"\"{publication}\"");
        using var response = await client.SendAsync(read, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        using var upload = new HttpRequestMessage(HttpMethod.Put, path);
        using var rejected = await client.SendAsync(upload, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
    }
}
