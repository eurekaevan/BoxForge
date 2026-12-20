using System.Collections.Immutable;
using System.Net;
using System.Text.RegularExpressions;

namespace BoxForge.Helpers;

internal static class DomainNameHelper
{
    internal static bool IsValid(string? value, bool allowWildcard = false) =>
        value is { Length: >= 1 and <= 253 }
        && !IPAddress.TryParse(value, out _)
        && !value.Split('.').Any(label => label.Length is < 1 or > 63
            || label[0] == '-' || label[^1] == '-'
            || label.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && !(allowWildcard && c == '*')));

    internal static List<string>? WildcardsToGoRegex(ImmutableArray<string> patterns) =>
        patterns.IsDefaultOrEmpty ? null : [.. patterns.Select(pattern =>
            "(?i)^" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal) + "$")];
}
