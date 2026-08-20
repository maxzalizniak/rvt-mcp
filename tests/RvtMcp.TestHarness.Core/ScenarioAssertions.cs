using Newtonsoft.Json.Linq;

namespace RvtMcp.TestHarness.Core;

public static class ScenarioAssertions
{
    public static AssertionResult Evaluate(AssertionSpec spec, JObject context, string repositoryRoot)
    {
        var actual = Resolve(spec.Actual, context);
        var baseline = Resolve(spec.Baseline, context);
        var expected = spec.Expected;
        var passed = spec.Type switch
        {
            "exists" => actual != null && actual.Type is not JTokenType.Null and not JTokenType.Undefined,
            "equal" => JToken.DeepEquals(actual, expected),
            "count" => Count(actual) == expected?.Value<int>(),
            "delta" => Numeric(actual) - Numeric(baseline) == expected?.Value<double>(),
            "file_exists" => File.Exists(ResolvePath(actual, repositoryRoot)),
            "file_version" => string.Equals(actual?.Value<string>(), expected?.Value<string>(), StringComparison.OrdinalIgnoreCase),
            "duration_under" => Numeric(actual) < expected?.Value<double>(),
            _ => false
        };

        return new AssertionResult
        {
            Type = spec.Type,
            Passed = passed,
            Message = spec.Message ?? $"{spec.Type}: {spec.Actual}",
            Actual = actual?.DeepClone(),
            Expected = expected?.DeepClone()
        };
    }

    public static JToken? Resolve(string? selector, JObject context)
    {
        if (string.IsNullOrWhiteSpace(selector)) return null;
        if (selector.StartsWith("$", StringComparison.Ordinal)) return context.SelectToken(selector, errorWhenNoMatch: false);
        return context.SelectToken("$." + selector, errorWhenNoMatch: false);
    }

    private static int? Count(JToken? token) => token switch
    {
        JArray array => array.Count,
        JObject obj => obj.Count,
        JValue { Type: JTokenType.String } value => value.Value<string>()?.Length,
        _ => null
    };

    private static double Numeric(JToken? token) => token?.Value<double>()
        ?? throw new InvalidOperationException("ASSERTION_VALUE_NOT_NUMERIC");

    private static string ResolvePath(JToken? token, string repositoryRoot)
    {
        var value = token?.Value<string>() ?? string.Empty;
        return Path.IsPathRooted(value) ? value : Path.GetFullPath(Path.Combine(repositoryRoot, value));
    }
}
