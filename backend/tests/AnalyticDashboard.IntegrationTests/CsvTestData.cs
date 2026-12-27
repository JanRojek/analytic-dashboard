using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.IntegrationTests;

internal static class CsvTestData
{
    public static DelimitedTextImportPlan Plan(int rows, params ImportColumnDefinition[] columns) =>
        new(
            new DelimitedTextImportConfiguration(',', CsvFileEncoding.Utf8, true, '"', '"', false),
            columns,
            validatedRowCount: rows
        );

    public static DelimitedTextImportPlan CountryPlan(int rows) =>
        Plan(rows, new("Country", "VARCHAR"), new("Amount", "BIGINT"));

    public static ImportJob CreateJob(
        ImportSourceFormat format,
        Guid versionId,
        string fileName,
        string storageKey,
        DelimitedTextImportPlan? plan = null) =>
        ImportJob.CreateValidated(format, versionId, fileName, storageKey, plan ?? CountryPlan(2));

    public static async Task<ConfirmImportSessionResponse> ConfirmAsync(
        HttpClient client,
        Guid ownerId,
        string content,
        string[] types,
        CancellationToken cancellationToken)
    {
        async Task<T> PostAsync<T>(string url, HttpContent body, HttpStatusCode expected)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = body };
            request.Headers.Add(TestAuthHandler.UserIdHeader, ownerId.ToString());
            request.Headers.Add("X-Aperture-Request", "fetch");
            using var response = await client.SendAsync(request, cancellationToken);
            Assert.Equal(expected, response.StatusCode);
            return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>(cancellationToken));
        }

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", "sales.csv");
        var upload = await PostAsync<JsonElement>("/datasets/import-sessions/csv", form, HttpStatusCode.Created);
        var url = $"/datasets/import-sessions/{upload.GetProperty("id").GetGuid()}";
        var preview = await PostAsync<JsonElement>(
            url + "/preview",
            JsonContent.Create(new ImportSessionPreviewRequest(upload.GetProperty("revision").GetInt64(), null)),
            HttpStatusCode.OK
        );
        var validated = await PostAsync<JsonElement>(
            url + "/validate",
            JsonContent.Create(new ImportSessionValidationRequest(preview.GetProperty("revision").GetInt64(), types)),
            HttpStatusCode.OK
        );

        return await PostAsync<ConfirmImportSessionResponse>(
            url + "/confirm",
            JsonContent.Create(new ConfirmImportSessionRequest(validated.GetProperty("revision").GetInt64(), "sales")),
            HttpStatusCode.Accepted
        );
    }
}
