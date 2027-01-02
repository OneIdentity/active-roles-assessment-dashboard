namespace ActiveRoles.Dashboard.Security;

/// <summary>A raw Access Template Link: the secured object, its trustees and the template's edsaATEList tokens.</summary>
public sealed record ArTemplateLinkRecord(
    string LinkName,
    string SecuredObjectDn,
    string AccessTemplateDn,
    string AccessTemplateName,
    IReadOnlyList<string> TrusteeSids,
    IReadOnlyList<string> AceTokens);
