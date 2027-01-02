using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace ActiveRoles.Dashboard.Security;

/// <summary>Raw permissions reported for one template in an effective template response.</summary>
public sealed record EffectiveTemplateEntry(string DistinguishedName, IReadOnlyList<string> PermissionValues);

/// <summary>Reads the effective-template response without interpreting its permission entries.</summary>
public static class EffectiveAccessTemplateEvidence
{
    public static bool TryParse(JsonElement item, string templateDn, out IReadOnlyList<EffectiveTemplateEntry> templates)
    {
        templates = [];
        if (item.ValueKind != JsonValueKind.Object
            || !item.TryGetProperty("edsvaEffectiveATEListXML", out var value))
            return false;
        if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 1)
            value = value[0];
        if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            return false;

        try
        {
            using var input = new StringReader(value.GetString()!);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 4_000_000
            });
            var document = XDocument.Load(reader);
            if (document.Root is not { Name.LocalName: "templates" } root || root.Name.Namespace != XNamespace.None
                || root.Elements().Any(element => element.Name != "template"))
                return false;

            var entries = new List<EffectiveTemplateEntry>();
            var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var template in root.Elements("template"))
            {
                if (template.Elements().Any(element => element.Name != "attribute")) return false;
                var attributes = template.Elements("attribute").ToList();
                var dns = attributes.Where(attribute => (string?)attribute.Attribute("name") == "distinguishedName").ToList();
                var permissionLists = attributes.Where(attribute => (string?)attribute.Attribute("name") == "edsaATEList").ToList();
                if (dns.Count != 1 || permissionLists.Count > 1 || !TryReadValues(dns[0], out var dnValues)
                    || dnValues.Count != 1 || !identities.Add(dnValues[0]))
                    return false;
                IReadOnlyList<string> permissions = [];
                if (permissionLists.Count == 1 && !TryReadValues(permissionLists[0], out permissions)) return false;
                entries.Add(new EffectiveTemplateEntry(dnValues[0], permissions));
            }
            if (!identities.Contains(templateDn)) return false;
            templates = entries;
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static bool TryReadValues(XElement attribute, out IReadOnlyList<string> values)
    {
        var elements = attribute.Elements().ToList();
        if (elements.Count == 0 || elements.Any(element => element.Name != "value" || element.HasElements || string.IsNullOrWhiteSpace(element.Value)))
        {
            values = [];
            return false;
        }
        values = elements.Select(element => element.Value).ToArray();
        return true;
    }
}
