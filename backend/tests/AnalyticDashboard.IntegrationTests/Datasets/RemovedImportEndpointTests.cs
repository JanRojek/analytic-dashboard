using System.Net;

namespace AnalyticDashboard.IntegrationTests.Datasets;

public sealed class RemovedImportEndpointTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task DirectCsvUpload_ShouldNotBeRouted()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/datasets/import/csv");
        request.Headers.Add(TestAuthHandler.UserIdHeader, Guid.NewGuid().ToString());
        request.Headers.Add("X-Aperture-Request", "fetch");
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent("Id,Value\n1,ok\n"u8.ToArray()), "file", "source.csv");
        request.Content = form;

        using var response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
