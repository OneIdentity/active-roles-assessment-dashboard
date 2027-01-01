using System.Net.Http.Json;
using System.Text.Json.Serialization;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Services;

public class RstsAuthService
{
    private readonly IOptionsMonitor<ActiveRolesConfig> _configMonitor;
    private readonly IHttpClientFactory _httpClientFactory;

    public RstsAuthService(IOptionsMonitor<ActiveRolesConfig> config, IHttpClientFactory httpClientFactory)
    {
        _configMonitor = config;
        _httpClientFactory = httpClientFactory;
    }

    public async Task<TokenResult> GetTokenAsync(string username, string password)
    {
        // Read the live configuration: the setup wizard writes RstsUrl/Resource after startup.
        var config = _configMonitor.CurrentValue;
        var client = _httpClientFactory.CreateClient("RSTS");

        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = username,
            ["password"] = password,
            ["resource"] = config.Resource
        };

        // Send the provider scope only when configured. Required when the RSTS has more than one
        // authentication provider; otherwise omitted so a single-provider RSTS defaults as before.
        var scope = config.RstsScope?.Trim();
        if (!string.IsNullOrEmpty(scope))
            form["scope"] = scope;

        var content = new FormUrlEncodedContent(form);

        try
        {
            var response = await client.PostAsync(config.RstsUrl, content);

            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                return new TokenResult { Success = false, Error = $"Authentication failed: {response.StatusCode}" };
            }

            var tokenResponse = await response.Content.ReadFromJsonAsync<TokenResponse>();
            return new TokenResult
            {
                Success = true,
                AccessToken = tokenResponse!.AccessToken,
                ExpiresIn = tokenResponse.ExpiresIn
            };
        }
        catch (Exception ex)
        {
            return new TokenResult { Success = false, Error = $"Connection error: {ex.Message}" };
        }
    }

    private class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }
    }
}

public class TokenResult
{
    public bool Success { get; set; }
    public string AccessToken { get; set; } = string.Empty;
    public int ExpiresIn { get; set; }
    public string? Error { get; set; }
}
