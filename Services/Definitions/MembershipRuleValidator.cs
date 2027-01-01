namespace ActiveRoles.Dashboard.Services.Definitions;

/// <summary>A single parsed Dynamic Group / Managed Unit membership rule.</summary>
public sealed record MembershipRule(int Index, string Raw, string Type, string? Guid, string? Filter);

/// <summary>Result of parsing a membership rule list.</summary>
public sealed record MembershipRuleParseResult(IReadOnlyList<MembershipRule> Rules, IReadOnlyList<string> Problems)
{
    public bool IsEmpty => Rules.Count == 0 && Problems.Count == 0;
}

/// <summary>
/// Parses and structurally validates Active Roles membership rules. Rules have the form
/// <c>[type;guid;filter]</c> where type is 0x1..0x6, or <c>[IDU]</c> (Managed Units only).
/// Query rules (0x1/0x2) require an LDAP filter; 0x3..0x6 require an empty third part.
/// No network calls are made; GUID resolution is the caller's responsibility.
/// </summary>
public static class MembershipRuleValidator
{
    public static readonly string[] GroupTargetTypes = ["0x5", "0x6"];

    public static MembershipRuleParseResult Parse(IEnumerable<string?> values, bool allowIdu)
    {
        var rules = new List<MembershipRule>();
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;
            foreach (var raw in SplitRules(value, problems))
            {
                if (!seen.Add(raw))
                    continue;
                index++;
                var rule = ParseRule(index, raw, allowIdu, problems);
                if (rule is not null)
                    rules.Add(rule);
            }
        }
        return new MembershipRuleParseResult(rules, problems);
    }

    private static IEnumerable<string> SplitRules(string value, List<string> problems)
    {
        var text = value.Trim();
        var i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i])) { i++; continue; }
            if (text[i] != '[')
            {
                var end = text.IndexOf('[', i);
                var junk = end < 0 ? text[i..] : text[i..end];
                problems.Add($"Unexpected text outside a rule: '{Truncate(junk.Trim())}'");
                if (end < 0) yield break;
                i = end;
                continue;
            }
            // Find matching ']' while honouring nested brackets in filters (none expected, but be safe).
            var depth = 0;
            var close = -1;
            for (var j = i; j < text.Length; j++)
            {
                if (text[j] == '[') depth++;
                else if (text[j] == ']' && --depth == 0) { close = j; break; }
            }
            if (close < 0)
            {
                problems.Add($"Rule is missing a closing bracket: '{Truncate(text[i..])}'");
                yield break;
            }
            yield return text.Substring(i + 1, close - i - 1);
            i = close + 1;
        }
    }

    private static MembershipRule? ParseRule(int index, string raw, bool allowIdu, List<string> problems)
    {
        if (raw.Trim().Equals("IDU", StringComparison.OrdinalIgnoreCase))
        {
            if (!allowIdu)
            {
                problems.Add($"Rule {index}: [IDU] is only valid for Managed Units");
                return null;
            }
            return new MembershipRule(index, raw, "IDU", null, null);
        }

        // Split into at most 3 parts: the filter itself may contain ';' in values.
        var first = raw.IndexOf(';');
        var second = first < 0 ? -1 : raw.IndexOf(';', first + 1);
        if (first < 0 || second < 0)
        {
            problems.Add($"Rule {index}: expected 3 parts separated by ';' but found {(first < 0 ? 1 : 2)}");
            return null;
        }
        var type = raw[..first].Trim().ToLowerInvariant();
        var guidPart = raw[(first + 1)..second].Trim();
        var filter = raw[(second + 1)..].Trim();

        if (type is not ("0x1" or "0x2" or "0x3" or "0x4" or "0x5" or "0x6"))
        {
            problems.Add($"Rule {index}: unknown rule type '{Truncate(type)}'");
            return null;
        }

        var valid = true;
        if (!System.Guid.TryParse(guidPart, out var guid))
        {
            problems.Add($"Rule {index} ({type}): '{Truncate(guidPart)}' is not a valid object GUID");
            valid = false;
        }

        if (type is "0x1" or "0x2")
        {
            if (filter.Length == 0)
            {
                problems.Add($"Rule {index} ({type}): query rule has no LDAP filter");
                valid = false;
            }
            else if (ValidateLdapFilter(filter) is { } error)
            {
                problems.Add($"Rule {index} ({type}): invalid LDAP filter - {error}");
                valid = false;
            }
        }
        else if (filter.Length != 0)
        {
            problems.Add($"Rule {index} ({type}): third part must be empty");
            valid = false;
        }

        return valid ? new MembershipRule(index, raw, type, guid.ToString("D"), filter.Length == 0 ? null : filter) : null;
    }

    /// <summary>Local LDAP filter (RFC 4515) syntax check. Returns null when valid, otherwise a reason.</summary>
    public static string? ValidateLdapFilter(string filter)
    {
        var pos = 0;
        var error = ParseFilter(filter, ref pos);
        if (error is not null) return error;
        while (pos < filter.Length && char.IsWhiteSpace(filter[pos])) pos++;
        return pos == filter.Length ? null : $"unexpected text after position {pos}";
    }

    private static string? ParseFilter(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
        if (pos >= s.Length || s[pos] != '(')
            return $"expected '(' at position {pos}";
        pos++;
        if (pos >= s.Length) return "unexpected end of filter";

        var op = s[pos];
        if (op is '&' or '|')
        {
            pos++;
            var count = 0;
            while (true)
            {
                while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
                if (pos >= s.Length) return "missing ')'";
                if (s[pos] == ')') break;
                var err = ParseFilter(s, ref pos);
                if (err is not null) return err;
                count++;
            }
            if (count == 0) return $"'{op}' has no sub-filters";
            pos++;
            return null;
        }
        if (op == '!')
        {
            pos++;
            var err = ParseFilter(s, ref pos);
            if (err is not null) return err;
            while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
            if (pos >= s.Length || s[pos] != ')') return "'!' must contain exactly one sub-filter";
            pos++;
            return null;
        }
        return ParseItem(s, ref pos);
    }

    private static string? ParseItem(string s, ref int pos)
    {
        var start = pos;
        var close = -1;
        for (var i = pos; i < s.Length; i++)
        {
            if (s[i] == '(') return $"unescaped '(' at position {i}";
            if (s[i] == ')') { close = i; break; }
        }
        if (close < 0) return "missing ')'";
        var item = s[start..close];
        pos = close + 1;

        var eq = item.IndexOf('=');
        if (eq <= 0) return $"'{Truncate(item)}' has no attribute or operator";
        var lhs = item[..eq];
        var value = item[(eq + 1)..];
        if (lhs.EndsWith('~') || lhs.EndsWith('>') || lhs.EndsWith('<'))
            lhs = lhs[..^1];
        else if (lhs.EndsWith(':'))
        {
            lhs = lhs[..^1];
            var parts = lhs.Split(':');
            if (parts.Length is < 2 or > 3 || parts[^1].Length == 0)
                return $"invalid extensible match '{Truncate(item)}'";
            lhs = parts[0];
            if (lhs.Length == 0 && parts.Length == 2) return $"invalid extensible match '{Truncate(item)}'";
            if (lhs.Length == 0) lhs = "x";
        }
        lhs = lhs.Trim();
        if (lhs.Length == 0) return $"'{Truncate(item)}' has no attribute name";
        foreach (var c in lhs)
            if (!(char.IsLetterOrDigit(c) || c is '-' or '.' or ';' or '_'))
                return $"invalid attribute name '{Truncate(lhs)}'";

        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\') continue;
            if (i + 2 >= value.Length || !Uri.IsHexDigit(value[i + 1]) || !Uri.IsHexDigit(value[i + 2]))
                return $"invalid escape sequence in '{Truncate(item)}'";
            i += 2;
        }
        return null;
    }

    private static string Truncate(string text) => text.Length <= 80 ? text : text[..77] + "...";
}
