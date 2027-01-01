using System.Buffers;
using System.Text.Json;

namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Helpers for reading the segment (domain) tag out of the raw <see cref="JsonElement"/>
/// items held by the AD Overview summaries. Mirrors the service-side attribute lookup
/// (direct property, or nested under an "attributes" object) so segmentation reads the
/// same value the rest of the app derives its per-item Domain from.
/// </summary>
public static class SegmentAttributes
{
    /// <summary>The Active Roles attribute carrying an AD object's NetBIOS domain name.</summary>
    public const string DomainAttribute = "edsaDomainNetbiosName";

    /// <summary>Reads the NetBIOS domain from a raw AD item; empty string when absent.</summary>
    public static string DomainOf(JsonElement element) => ReadAttr(element, DomainAttribute);

    /// <summary>Reads an arbitrary attribute from a raw AD item; empty string when absent.</summary>
    public static string AttrOf(JsonElement element, string name) => ReadAttr(element, name);

    /// <summary>
    /// Reads a multi-valued attribute from a raw item as individual string values.
    /// Handles both a JSON array of values and a single scalar value, and looks in the
    /// direct property or under a nested "attributes" object. Returns an empty sequence
    /// when the attribute is absent.
    /// </summary>
    public static IEnumerable<string> MultiAttrOf(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            yield break;

        JsonElement val;
        if (!element.TryGetProperty(name, out val))
        {
            if (!element.TryGetProperty("attributes", out var attrs)
                || attrs.ValueKind != JsonValueKind.Object
                || !attrs.TryGetProperty(name, out val))
            {
                yield break;
            }
        }

        if (val.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in val.EnumerateArray())
            {
                var s = item.ValueKind == JsonValueKind.String ? item.GetString() : item.GetRawText();
                if (!string.IsNullOrWhiteSpace(s))
                    yield return s;
            }
        }
        else if (val.ValueKind == JsonValueKind.String)
        {
            var s = val.GetString();
            if (!string.IsNullOrWhiteSpace(s))
                yield return s;
        }
    }

    /// <summary>
    /// Returns a copy of <paramref name="element"/> with the property <paramref name="name"/>
    /// removed, looking both at the top level and inside a nested <c>attributes</c> object
    /// (mirroring how <see cref="ReadAttr"/>/<see cref="MultiAttrOf"/> resolve attributes). Used
    /// to drop bulky multi-valued payloads (e.g. group <c>member</c> DN lists) before persisting
    /// raw items to the session store. When the attribute is absent the original element is
    /// returned unchanged.
    /// </summary>
    public static JsonElement WithoutAttribute(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return element;

        bool atTop = element.TryGetProperty(name, out _);
        bool inAttrs = element.TryGetProperty("attributes", out var attrsProbe)
            && attrsProbe.ValueKind == JsonValueKind.Object
            && attrsProbe.TryGetProperty(name, out _);

        if (!atTop && !inAttrs)
            return element;

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var prop in element.EnumerateObject())
            {
                if (atTop && string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (inAttrs && prop.NameEquals("attributes"))
                {
                    writer.WritePropertyName(prop.Name);
                    writer.WriteStartObject();
                    foreach (var attr in prop.Value.EnumerateObject())
                    {
                        if (string.Equals(attr.Name, name, StringComparison.OrdinalIgnoreCase))
                            continue;
                        attr.WriteTo(writer);
                    }
                    writer.WriteEndObject();
                    continue;
                }

                prop.WriteTo(writer);
            }
            writer.WriteEndObject();
        }

        var reader = new Utf8JsonReader(buffer.WrittenSpan);
        using var doc = JsonDocument.ParseValue(ref reader);
        return doc.RootElement.Clone();
    }

    private static string ReadAttr(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return string.Empty;

        if (element.TryGetProperty(name, out var val))
            return val.ValueKind == JsonValueKind.String ? val.GetString() ?? string.Empty : val.GetRawText();

        if (element.TryGetProperty("attributes", out var attrs)
            && attrs.ValueKind == JsonValueKind.Object
            && attrs.TryGetProperty(name, out var attrVal))
        {
            return attrVal.ValueKind == JsonValueKind.String ? attrVal.GetString() ?? string.Empty : attrVal.GetRawText();
        }

        return string.Empty;
    }

    /// <summary>
    /// The Active Roles attribute carrying, per object, the DNs of the Access Template Links
    /// that are effective on it. Each DN has the form
    /// <c>CN=&lt;LinkGuid&gt;,CN=AT Links,CN=Configuration</c>; the link GUID is the join key
    /// into <see cref="Services.ArPermissionModel.LinksByGuid"/>.
    /// </summary>
    public const string EffectiveLinksAttribute = "edsvaATLinksEffective";

    /// <summary>The Active Roles / AD attribute carrying an object's structural class.</summary>
    public const string ClassAttribute = "objectClass";

    /// <summary>
    /// Extracts the Access Template Link GUIDs effective on a raw AD item by reading
    /// <see cref="EffectiveLinksAttribute"/> and pulling the CN=&lt;guid&gt; component out of
    /// each link DN. Returns an empty sequence when the attribute is absent.
    /// </summary>
    public static IEnumerable<string> EffectiveLinksOf(JsonElement element)
    {
        foreach (var dn in MultiAttrOf(element, EffectiveLinksAttribute))
        {
            var guid = LinkGuidFromDn(dn);
            if (!string.IsNullOrEmpty(guid))
                yield return guid;
        }
    }

    /// <summary>
    /// Reads an object's structural class (last value of <see cref="ClassAttribute"/>, e.g.
    /// <c>user</c> / <c>group</c>), lowercased; empty string when absent.
    /// </summary>
    public static string ClassOf(JsonElement element)
    {
        string? last = null;
        foreach (var c in MultiAttrOf(element, ClassAttribute))
            last = c;
        return last?.ToLowerInvariant() ?? string.Empty;
    }

    /// <summary>
    /// Pulls the link GUID out of an <see cref="EffectiveLinksAttribute"/> DN
    /// (<c>CN=&lt;guid&gt;,CN=AT Links,...</c>). Returns empty when the DN is not in that shape.
    /// </summary>
    public static string LinkGuidFromDn(string? dn)
    {
        if (string.IsNullOrWhiteSpace(dn))
            return string.Empty;

        var trimmed = dn.TrimStart();
        const string cnPrefix = "CN=";
        if (!trimmed.StartsWith(cnPrefix, StringComparison.OrdinalIgnoreCase))
            return string.Empty;

        var start = cnPrefix.Length;
        var comma = trimmed.IndexOf(',', start);
        var value = comma < 0 ? trimmed[start..] : trimmed[start..comma];
        return value.Trim().Trim('{', '}');
    }
}
