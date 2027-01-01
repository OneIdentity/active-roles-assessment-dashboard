namespace ActiveRoles.Dashboard.Models;

public class DashboardInfo
{
    public string Key { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string Image { get; init; } = string.Empty;
    public bool RequiresAdmin { get; init; }
    public CategorySortOrder CategoryOrder { get; init; } = CategorySortOrder.Custom;

    public static readonly DashboardInfo ActiveRoles = new()
    {
        Key = "ActiveRoles",
        Title = "Active Roles",
        Subtitle = "Active Roles configuration KPIs",
        Url = "/ActiveRoles",
        Image = "images/Active Roles.png",
        RequiresAdmin = true,
        CategoryOrder = CategorySortOrder.AtoZ
    };

    public static readonly DashboardInfo ActiveDirectory = new()
    {
        Key = "ActiveDirectory",
        Title = "Active Directory",
        Subtitle = "Active Directory KPIs",
        Url = "/ActiveDirectory",
        Image = "images/Active Directory.png",
        CategoryOrder = CategorySortOrder.AtoZ
    };

    public static readonly DashboardInfo EntraId = new()
    {
        Key = "EntraId",
        Title = "Entra ID",
        Subtitle = "Entra ID KPIs",
        Url = "/EntraId",
        Image = "images/Entra ID.png",
        CategoryOrder = CategorySortOrder.AtoZ
    };

    public static readonly DashboardInfo Licensing = new()
    {
        Key = "Licensing",
        Title = "Licensing",
        Subtitle = "Licensing and compliance KPIs",
        Url = "/Licensing",
        Image = "images/Licensing.png"
    };

    public static readonly DashboardInfo Exchange = new()
    {
        Key = "Exchange",
        Title = "Microsoft Exchange",
        Subtitle = "Microsoft Exchange (on-premises) KPIs",
        Url = "/Exchange",
        Image = "images/exchange.svg"
    };

    public static readonly IReadOnlyList<DashboardInfo> All = [ActiveRoles, ActiveDirectory, EntraId, Exchange, Licensing];
}
