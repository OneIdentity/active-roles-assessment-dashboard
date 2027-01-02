using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Connector;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ActiveRoles.Dashboard.Pages;

public class LoginModel : PageModel
{
    private readonly RstsAuthService _authService;
    private readonly IStringLocalizer<LoginModel> _localizer;
    private readonly UserSettingsService _userSettings;
    private readonly DashboardCacheHolder _cache;
    private readonly DirectoryFactsResolver _directoryFacts;
    private readonly PerUserSummaryCache _userCache;
    private readonly RoleService _roleService;
    private readonly ILogger<LoginModel> _logger;

    public LoginModel(RstsAuthService authService, IStringLocalizer<LoginModel> localizer, UserSettingsService userSettings, DashboardCacheHolder cache, DirectoryFactsResolver directoryFacts, PerUserSummaryCache userCache, RoleService roleService, ILogger<LoginModel> logger)
    {
        _authService = authService;
        _localizer = localizer;
        _userSettings = userSettings;
        _cache = cache;
        _directoryFacts = directoryFacts;
        _userCache = userCache;
        _roleService = roleService;
        _logger = logger;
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

        // A new sign-in requires fresh directory facts; do not replace an existing session token
        // until that evaluation succeeds.
        FreshDirectoryFacts fresh;
        try
        {
            fresh = await _directoryFacts.ResolveFreshAsync(tokenResult.AccessToken, Username);
        }
        catch (Exception ex) when ((ex is HttpRequestException or JsonException or InvalidDataException or InvalidOperationException or TaskCanceledException or CryptographicException)
            && !HttpContext.RequestAborted.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Sign-in directory evaluation failed for {Username}.", Username);
            ErrorMessage = _localizer["DirectoryUnavailable"];
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return Page();
        }
        var facts = fresh.Facts;

        // Store token in session to avoid cookie size limits truncating the token.
        HttpContext.Session.SetString("AccessToken", tokenResult.AccessToken);
        HttpContext.Session.SetString("TokenExpiry", DateTime.UtcNow.AddSeconds(tokenResult.ExpiresIn).ToString("o"));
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
