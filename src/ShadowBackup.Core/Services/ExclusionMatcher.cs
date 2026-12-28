using System.Text.RegularExpressions;

namespace ShadowBackup.Core.Services;

/// <summary>
/// Маски исключений: без разделителя (например, *.tmp или node_modules) проверяются по имени
/// файла/папки на любом уровне; с разделителем (cache\*) — по пути относительно источника.
/// </summary>
public sealed class ExclusionMatcher
{
    private sealed record Rule(Regex Regex, bool MatchFullPath);

    private readonly List<Rule> _rules = new();

    public ExclusionMatcher(IEnumerable<string>? patterns)
    {
        if (patterns == null) return;
        foreach (var raw in patterns)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var pattern = raw.Trim().Replace('/', '\\');
            while (pattern.StartsWith(@".\", StringComparison.Ordinal)) pattern = pattern[2..];
            pattern = pattern.TrimStart('\\');
            if (pattern.Length == 0) continue;

            var matchFullPath = pattern.Contains('\\');
            var regexText = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            var regex = new Regex(regexText, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
            _rules.Add(new Rule(regex, matchFullPath));
        }
    }

    public bool HasRules => _rules.Count > 0;

    public bool IsExcluded(string relativePath, string name, bool isDirectory)
    {
        if (_rules.Count == 0) return false;
        var normalizedRelative = relativePath.Replace('/', '\\');
        foreach (var rule in _rules)
        {
            if (rule.MatchFullPath)
            {
                if (rule.Regex.IsMatch(normalizedRelative)) return true;
            }
            else
            {
                if (rule.Regex.IsMatch(name)) return true;
            }
        }
        return false;
    }
}
