namespace AnalyticDashboard.Api.Endpoints;

internal static class ListParameters
{
    internal static IResult InvalidListParameter<TEnum>(string parameter)
        where TEnum : struct, Enum =>
        Results.ValidationProblem(new Dictionary<string, string[]>
        {
            [parameter] = [$"Allowed values: {string.Join(", ", Enum.GetNames<TEnum>())}."]
        });

    internal static bool TryParseNamedValues<TEnum>(string[]? values, out TEnum[] result)
        where TEnum : struct, Enum
    {
        values ??= [];
        result = new TEnum[values.Length];

        for (var index = 0; index < values.Length; index++)
        {
            if (!TryParseNamedValue(values[index], out result[index]))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool TryParseNamedValue<TEnum>(string value, out TEnum result)
        where TEnum : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out result)
        && string.Equals(value, Enum.GetName(result), StringComparison.OrdinalIgnoreCase);
}
