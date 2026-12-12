using System.Net;
using System.Net.Http.Json;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AnalyticDashboard.IntegrationTests.Auth;

public sealed class IdentityInputTests
{
    [Theory]
    [InlineData("register", HttpStatusCode.BadRequest, false)]
    [InlineData("login", HttpStatusCode.Unauthorized, false)]
    [InlineData("forgot-password", HttpStatusCode.NoContent, false)]
    [InlineData("resend-confirmation", HttpStatusCode.NoContent, false)]
    [InlineData("register", HttpStatusCode.BadRequest, true)]
    [InlineData("login", HttpStatusCode.Unauthorized, true)]
    [InlineData("forgot-password", HttpStatusCode.NoContent, true)]
    [InlineData("resend-confirmation", HttpStatusCode.NoContent, true)]
    public async Task OversizedEmailNeverReachesTheNormalizer(
        string route,
        HttpStatusCode expected,
        bool exceedsOnlyTheUtf16Limit)
    {
        await using var application = new CustomWebApplicationFactory(
            "Host=localhost;Database=unused;Username=unused", useTestAuthentication: false);
        await using var factory = application.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.RemoveAll<ILookupNormalizer>();
            services.AddSingleton<ILookupNormalizer>(new UnexpectedNormalizer());
        }));
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync($"/auth/{route}", new
        {
            Email = (exceedsOnlyTheUtf16Limit
                ? string.Concat(Enumerable.Repeat("\U0001F680", 128))
                : new string('a', 257)) + "@example.com",
            DisplayName = "Validation test",
            Password = "Example-password!23",
            RememberMe = false
        }, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    private sealed class UnexpectedNormalizer : ILookupNormalizer
    {
        public string NormalizeName(string? name) => throw new InvalidOperationException();
        public string NormalizeEmail(string? email) => throw new InvalidOperationException();
    }
}
