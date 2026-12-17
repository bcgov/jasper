using System;
using System.Text.RegularExpressions;

namespace Scv.Api.Models;

internal static class OrderReportingDescriptions
{
    // Split PascalCase descriptions at word boundaries while preserving acronyms.
    public static string DescribeStatus(string code) =>
        Regex.Replace(code, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ",
            RegexOptions.None, TimeSpan.FromMilliseconds(100));
}
