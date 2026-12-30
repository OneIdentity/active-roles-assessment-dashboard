using System.Globalization;
using System.Security.Claims;
using ActiveRolesDashboard.Models;
using ActiveRolesDashboard.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ActiveRolesDashboard.Pages;

public class LoginModel : PageModel
{
    private readonly RstsAuthService _authService;
    private readonly IStringLocalizer<LoginModel> _localizer;
    private readonly UserSettingsService _userSettings;
    private readonly DashboardCacheHolder _cache;
    private readonly DirectoryFactsResolver _directoryFacts;
    private readonly PerUserSummaryCache _userCache;
    private readonly RoleService _roleService;

    public LoginModel(RstsAuthService authService, IStringLocalizer<LoginModel> localizer, UserSettingsService userSettings, DashboardCacheHolder cache, DirectoryFactsResolver directoryFacts, PerUserSummaryCache userCache, RoleService roleService)
    {
        _authService = authService;
        _localizer = localizer;
        _userSettings = userSettings;
        _cache = cache;
        _directoryFacts = directoryFacts;
        _userCache = userCache;
        _roleService = roleService;
    }

    [BindProperty]
    public string Username { get; set; } = string.Empty;

    [BindProperty]
    public string Password { get; set; } = string.Empty;

    public string? ErrorMessage { get; set; }

    /// <summary>
    /// True when the shared data cache could not be built (e.g. Active Roles unreachable at
    /// startup). Surfaced on page load so the user sees the outage and Sign In is disabled,
    /// rather than only discovering the fault after attempting to log in.
    /// </summary>
    public bool CacheFaulted { get; private set; }

    public IReadOnlyList<SupportedLanguage> Languages { get; } = SupportedLanguage.All;

    public SupportedLanguage SelectedLanguage =>
        Languages.FirstOrDefault(l => l.Code == CultureInfo.CurrentUICulture.Name)
        ?? Languages.FirstOrDefault(l => l.Code == CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)
        ?? Languages.First(l => l.Code == SupportedLanguage.DefaultCode);

    public void OnGet()
    {
        CacheFaulted = _cache.State == CacheState.Faulted;
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        if (string.IsNullOrEmpty(Username) || string.IsNullOrEmpty(Password))
        {
            ErrorMessage = _localizer["UsernamePasswordRequired"];
            return Page();
        }

        var tokenResult = await _authService.GetTokenAsync(Username, Password);

        if (!tokenResult.Success)
        {
            ErrorMessage = tokenResult.Error ?? _localizer["AuthenticationFailed"];
            return Page();
        }

        // Store token in session to avoid cookie size limits truncating the token
        HttpContext.Session.SetString("AccessToken", tokenResult.AccessToken);
        HttpContext.Session.SetString("TokenExpiry", DateTime.UtcNow.AddSeconds(tokenResult.ExpiresIn).ToString("o"));

        // Evaluate the user's directory facts (Active Roles admin flag + dashboard role) at login.
        // Unlike the lazy per-request path, this forces a FRESH directory evaluation (bypassing the
        // app-scope fact cache) so a role-group membership change made between logins is picked up
        // immediately. A single group-graph enumeration is shared across the admin and role checks.
        // The fresh results are cached at app scope and mirrored into session, tagged with the
        // directory-facts epoch so a superset rebuild still forces a re-evaluation on the user's
        // next request.
        var fresh = await _directoryFacts.ResolveFreshAsync(tokenResult.AccessToken, Username);
        var facts = fresh.Facts;

        DashboardDataService.ClearViewerSidSet(HttpContext.Session);
        var usesDelegatedVisibility = !facts.IsActiveRolesAdmin
            && _roleService.GetPermissions(facts.Role).Contains(DashboardPermission.UseDelegatedPermissionsForVisibility);
        if (fresh.Changed || usesDelegatedVisibility)
        {
            _userCache.ClearUserData(Username);
        }

        HttpContext.Session.SetString("IsActiveRolesAdmin", facts.IsActiveRolesAdmin.ToString());
        HttpContext.Session.SetString("DashboardRole", facts.Role.ToString());
        HttpContext.Session.SetString("DirectoryFactsEpoch", facts.Epoch.ToString());

        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, Username)
        };

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);

        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal,
            new AuthenticationProperties { IsPersistent = false, RedirectUri = null, ExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(tokenResult.ExpiresIn) });

        // Resolve the newly authenticated user's saved language. Once authenticated this is the
        // single source of truth, so align the culture cookie with it (rather than the pre-auth
        // login-page selection) and localize the post-login overlay message in that culture.
        var userLanguage = ResolveUserLanguage(Username);
        if (userLanguage is not null)
        {
            Response.Cookies.Append(
                CookieRequestCultureProvider.DefaultCookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(userLanguage)),
                new CookieOptions { Path = string.IsNullOrEmpty(Request.PathBase) ? "/" : Request.PathBase.Value, MaxAge = TimeSpan.FromDays(365) });
        }
        else
        {
            Response.Cookies.Delete(CookieRequestCultureProvider.DefaultCookieName);
        }

        // No-JS fallback: full-page form POST expects an HTML redirect page rather than JSON.
        if (!AcceptsJson())
        {
            RedirectUrl = $"{Request.PathBase}/app/";
            return Page();
        }

        return new JsonResult(new
        {
            redirectUrl = $"{Request.PathBase}/app/",
            loadingMessage = LocalizeInCulture("LoadingData", userLanguage)
        });
    }

    private bool AcceptsJson()
    {
        var accept = Request.Headers.Accept.ToString();
        return accept.Contains("application/json", StringComparison.OrdinalIgnoreCase);
    }

    private string? ResolveUserLanguage(string username)
    {
        if (string.IsNullOrEmpty(username))
            return null;

        var language = _userSettings.Load(username).Language;
        return SupportedLanguage.All.Any(l => l.Code == language) ? language : null;
    }

    private string LocalizeInCulture(string key, string? cultureCode)
    {
        if (string.IsNullOrEmpty(cultureCode))
            return _localizer[key];

        var original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultureCode);
            return _localizer[key];
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }

    public string? RedirectUrl { get; set; }
}
