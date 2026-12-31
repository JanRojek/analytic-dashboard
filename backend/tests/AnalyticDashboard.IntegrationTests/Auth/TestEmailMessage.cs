namespace AnalyticDashboard.IntegrationTests.Auth;

public sealed record TestEmailMessage(
    string RecipientEmail,
    string Subject,
    string HtmlBody
);
