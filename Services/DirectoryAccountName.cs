using System.Text.Json;
using ActiveRolesDashboard.Models;

namespace ActiveRolesDashboard.Services;

internal readonly record struct DirectoryAccountName(string SearchValue, string? Domain, bool IsUpn)
{
    public string SearchAttribute => IsUpn ? "userPrincipalName" : "samAccountName";

    public static bool TryParse(string username, out DirectoryAccountName account)
    {
        account = default;
        if (string.IsNullOrWhiteSpace(username)) return false;
        var slash = username.IndexOf('\\');
        var at = username.IndexOf('@');
        if ((slash >= 0 && (slash == 0 || slash == username.Length - 1 || slash != username.LastIndexOf('\\') || at >= 0))
            || (at >= 0 && (at == 0 || at == username.Length - 1 || at != username.LastIndexOf('@'))))
            return false;

        account = new DirectoryAccountName(slash >= 0 ? username[(slash + 1)..] : username,
            slash >= 0 ? username[..slash] : null, at >= 0);
        return true;
    }

    public bool Matches(JsonElement user)
    {
        var name = ReadSingle(user, IsUpn ? "userPrincipalName" : "sAMAccountName");
        return IsUser(user) && string.Equals(name, SearchValue, StringComparison.OrdinalIgnoreCase)
            && (Domain is null || string.Equals(ReadSingle(user, SegmentAttributes.DomainAttribute), Domain, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsUser(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("objectClass", out var value)) return false;
        return value.ValueKind == JsonValueKind.String
            ? string.Equals(value.GetString(), "user", StringComparison.OrdinalIgnoreCase)
            : value.ValueKind == JsonValueKind.Array && value.EnumerateArray().Any(v =>
                v.ValueKind == JsonValueKind.String && string.Equals(v.GetString(), "user", StringComparison.OrdinalIgnoreCase));
    }

    private static string? ReadSingle(JsonElement item, string attribute)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(attribute, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 1) value = value[0];
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
