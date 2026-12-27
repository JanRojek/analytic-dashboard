using System.Net;
using System.Net.Http.Json;
using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Services.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using AnalyticDashboard.IntegrationTests.Import;

namespace AnalyticDashboard.IntegrationTests.Analytics;

[Collection<ImportPreviewAndValidationCollection>]
public sealed class QueryDatasetEndpointTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public QueryDatasetEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Theory]
    [InlineData("Sum", 40d, 20d)]
    [InlineData("Average", 20d, 20d)]
    [InlineData("Min", 10d, 20d)]
    [InlineData("Max", 30d, 20d)]
    [InlineData("Count", 2d, 1d)]
    [InlineData("sUm", 40d, 20d)]
    [InlineData("0", 40d, 20d)]
    [InlineData("4", 2d, 1d)]
    public async Task QueryDataset_ShouldGroupAndAggregateNumericColumn(
        string aggregation,
        double expectedPoland,
        double expectedGermany)
    {
        var userId = Guid.NewGuid();

        var resourceOwnerId = userId;


        string? sourceStorageKey = null;
        string? resultStorageKey = null;

        try
        {
            var importResult = await CsvTestData.ConfirmAsync(
                _fixture.Client,
                userId,
                """
                Name,Amount,Country
                Alice,10,Poland
                Bob,20,Germany
                Charlie,30,Poland
                """,
                ["VARCHAR", "BIGINT", "VARCHAR"],
                CancellationToken
            );

            await using (var scope =
                _fixture.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider
                    .GetRequiredService<AppDbContext>();

                var importJob = await dbContext.ImportJobs
                    .AsNoTracking()
                    .SingleAsync(
                        job =>
                            job.Id == importResult.ImportJobId,
                        CancellationToken
                    );

                sourceStorageKey =
                    importJob.SourceStorageKey;
            }

            await using (var scope =
                _fixture.Services.CreateAsyncScope())
            {
                var processor = scope.ServiceProvider
                    .GetRequiredService<ImportJobProcessor>();

                var processed =
                    await processor.ProcessNextAsync(
                        CancellationToken
                    );

                Assert.True(
                    processed
                );
            }

            await using (var scope =
                _fixture.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider
                    .GetRequiredService<AppDbContext>();

                var version = await dbContext.DatasetVersions
                    .AsNoTracking()
                    .SingleAsync(
                        entity =>
                            entity.Id
                            == importResult.DatasetVersionId,
                        CancellationToken
                    );

                Assert.Equal(
                    DatasetVersionStatus.Ready,
                    version.Status
                );

                resultStorageKey =
                    version.StorageKey;

                Assert.NotNull(
                    resultStorageKey
                );
            }

            using var queryRequest = CreateQueryRequest(
                importResult.DatasetId,
                userId,
                aggregation
            );

            using var queryResponse =
                await _fixture.Client.SendAsync(
                    queryRequest,
                    CancellationToken
                );

            Assert.Equal(
                HttpStatusCode.OK,
                queryResponse.StatusCode
            );

            var result = await queryResponse.Content
                .ReadFromJsonAsync<QueryDatasetResponse>(
                    CancellationToken
                );

            Assert.NotNull(
                result
            );

            Assert.Equal(
                2,
                result.Items.Count
            );

            var poland = result.Items.Single(
                item => item.Label == "Poland"
            );

            var germany = result.Items.Single(
                item => item.Label == "Germany"
            );

            Assert.Equal(
                expectedPoland,
                poland.Value
            );

            Assert.Equal(
                expectedGermany,
                germany.Value
            );
        }
        finally
        {
            await using var scope =
                _fixture.Services.CreateAsyncScope();

            var fileStorage = scope.ServiceProvider
                .GetRequiredService<IFileStorage>();

            if (sourceStorageKey is not null)
            {
                await fileStorage.DeleteAsync(
                    sourceStorageKey,
                    CancellationToken
                );
            }

            if (resultStorageKey is not null)
            {
                await fileStorage.DeleteAsync(
                    resultStorageKey,
                    CancellationToken
                );
            }
        }
    }

    [Fact]
    public async Task QueryAndProfile_ShouldDivideOnlyAfterSummingExactValues()
    {
        var owner = Guid.NewGuid();
        var result = await CsvTestData.ConfirmAsync(_fixture.Client, owner,
            "Country,Amount,Small,Unsigned,Signed,Wide\nA,9007199254740993,0.00001,18446744073709551615,9223372036854775807,0.99999999999999999999999999999999999999\n"
            + "A,-9007199254740992,0,18446744073709551614,9223372036854775806,0.99999999999999999999999999999999999999\n",
            ["VARCHAR", "DECIMAL(38,0)", "DECIMAL(10,5)", "UBIGINT", "BIGINT", "DECIMAL(38,38)"], CancellationToken);
        await using var scope = _fixture.Services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<ImportJobProcessor>().ProcessNextAsync(CancellationToken));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/datasets/{result.DatasetId}/profile");
        request.Headers.Add(TestAuthHandler.UserIdHeader, owner.ToString());
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);
        response.EnsureSuccessStatusCode();
        var profile = await response.Content.ReadFromJsonAsync<DatasetProfileResponse>(CancellationToken);
        Assert.NotNull(profile);
        var amount = profile.Columns.Single(c => c.Name == "Amount");
        Assert.Equal(0.5, amount.Avg);
        Assert.Equal("0.5", amount.AvgExactValue);
        Assert.False(amount.AvgIsApproximate);
        var small = profile.Columns.Single(c => c.Name == "Small");
        Assert.Equal(0.000005, small.Avg);
        Assert.Equal("0.000005", small.AvgExactValue);

        var average = Assert.Single(await QueryAsync(result.DatasetId, owner, "Amount", "Average"));
        Assert.Equal("0.5", average.ExactValue);
        Assert.Equal(0.5, average.Value);
        Assert.False(average.IsApproximate);
        Assert.Equal("18446744073709551613", Assert.Single(
            await QueryAsync(result.DatasetId, owner, "Signed", "Sum")).ExactValue);
        Assert.Equal("1.99999999999999999999999999999999999998", Assert.Single(
            await QueryAsync(result.DatasetId, owner, "Wide", "Sum")).ExactValue);
        Assert.Equal("0.99999999999999999999999999999999999999",
            profile.Columns.Single(c => c.Name == "Wide").AvgExactValue);

        foreach (var (operation, expected) in new[]
        {
            ("Sum", "36893488147419103229"), ("Min", "18446744073709551614"),
            ("Max", "18446744073709551615"), ("Count", "2"), ("Average", "18446744073709551614.5")
        })
        {
            var item = Assert.Single(await QueryAsync(result.DatasetId, owner, "Unsigned", operation));
            Assert.Equal(expected, item.ExactValue);
            Assert.False(item.IsApproximate);
        }
    }

    [Fact]
    public async Task Query_ShouldRankExactMeansAndCombineOtherUsingOriginalCounts()
    {
        var owner = Guid.NewGuid();
        const string largest = "99999999999999999999999999999999999999";
        var text = "Country,Amount\n" + string.Concat(Enumerable.Range(1, 18).Select(i => $"G{i},{largest}\n"))
            + $"X,{largest}\nX,{largest}\n"
            + "Z,9007199254740993\nA,9007199254740992\nB,1\nB,1\nC,0\nC,0\nC,0\nC,\n";
        var result = await CsvTestData.ConfirmAsync(_fixture.Client, owner, text,
            ["VARCHAR", "DECIMAL(38,0)"], CancellationToken);
        await using var scope = _fixture.Services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<ImportJobProcessor>().ProcessNextAsync(CancellationToken));

        var averages = await QueryAsync(result.DatasetId, owner, "Amount", "Average");
        Assert.Equal(21, averages.Count);
        Assert.Equal(largest, averages.Single(item => item.Label == "X").ExactValue);
        Assert.Equal("Z", averages[19].Label);
        Assert.Equal("Other (3)", averages[20].Label);
        Assert.True(averages[20].IsApproximate);
        Assert.Null(averages[20].ExactValue);
        Assert.Equal(1501199875790165.8, averages[20].Value);

        var sums = await QueryAsync(result.DatasetId, owner, "Amount", "Sum");
        Assert.Equal("199999999999999999999999999999999999998", sums[0].ExactValue);
        Assert.Equal("9007199254740994", sums[20].ExactValue);
    }

    [Fact]
    public async Task Query_ShouldOrderEqualMeansLikeSqlForUnicodeAndNullLabels()
    {
        var owner = Guid.NewGuid();
        var result = await CsvTestData.ConfirmAsync(_fixture.Client, owner,
            "Country,Amount\n\U00010000,1\n\uE000,1\n,1\nA,1\n",
            ["VARCHAR", "BIGINT"], CancellationToken);
        await using var scope = _fixture.Services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<ImportJobProcessor>().ProcessNextAsync(CancellationToken));
        var sql = await QueryAsync(result.DatasetId, owner, "Amount", "Sum");
        var averages = await QueryAsync(result.DatasetId, owner, "Amount", "Average");
        Assert.Equal(new string?[] { "A", "\uE000", "\U00010000", null }, sql.Select(item => item.Label));
        Assert.Equal(sql.Select(item => item.Label), averages.Select(item => item.Label));
    }

    [Fact]
    public async Task QueryAndProfile_ShouldReportNonFiniteAggregatesWithoutSerializingInfinity()
    {
        var owner = Guid.NewGuid();
        var number = new System.Numerics.BigInteger(1e308).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var result = await CsvTestData.ConfirmAsync(_fixture.Client, owner,
            $"Country,Amount\nA,{number}\nA,{number}\n", ["VARCHAR", "DOUBLE"], CancellationToken);
        await using var scope = _fixture.Services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<ImportJobProcessor>().ProcessNextAsync(CancellationToken));
        foreach (var operation in new[] { "Sum", "Average" })
        {
            using var query = CreateQueryRequest(result.DatasetId, owner, operation);
            using var response = await _fixture.Client.SendAsync(query, CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/datasets/{result.DatasetId}/profile");
        request.Headers.Add(TestAuthHandler.UserIdHeader, owner.ToString());
        using var profileResponse = await _fixture.Client.SendAsync(request, CancellationToken);
        profileResponse.EnsureSuccessStatusCode();
        var profile = await profileResponse.Content.ReadFromJsonAsync<DatasetProfileResponse>(CancellationToken);
        Assert.NotNull(profile);
        var amount = profile.Columns.Single(c => c.Name == "Amount");
        Assert.Null(amount.Avg);
        Assert.Equal("NonFiniteAggregate", amount.AvgError);
    }

    private async Task<IReadOnlyList<QueryDatasetItemResponse>> QueryAsync(
        Guid datasetId, Guid owner, string measure, string aggregation)
    {
        using var request = CreateQueryRequest(datasetId, owner, aggregation);
        request.Content = JsonContent.Create(new QueryDatasetRequest("Country", measure, aggregation));
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<QueryDatasetResponse>(CancellationToken);
        Assert.NotNull(result);
        return result.Items;
    }

    private static HttpRequestMessage CreateQueryRequest(
        Guid datasetId,
        Guid userId,
        string aggregation)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/datasets/{datasetId}/query"
        );

        request.Headers.Add(
            TestAuthHandler.UserIdHeader,
            userId.ToString()
        );

        request.Content = JsonContent.Create(
            new QueryDatasetRequest(
                "Country",
                "Amount",
                aggregation
            )
        );

        return request;
    }

}
