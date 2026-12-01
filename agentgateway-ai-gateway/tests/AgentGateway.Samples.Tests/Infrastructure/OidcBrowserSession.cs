using System.Net;
using System.Text.RegularExpressions;

namespace AgentGateway.Samples.Tests;

/// <summary>
/// A browser-shaped client that completed the OIDC Authorization Code flow
/// against Keycloak, so its requests carry the gateway's encrypted session
/// cookie. Role rules in <c>ui.policies</c> only run for session traffic, which
/// is why a bearer token cannot stand in for this.
/// </summary>
/// <remarks>
/// Redirects and cookies are handled by hand because Keycloak's dev-mode
/// cookies are marked <c>Secure</c> while the sample runs over plain HTTP.
/// <see cref="CookieContainer"/> honours that flag and drops them, so the
/// <c>Secure</c> attribute is stripped before the cookie is stored.
/// </remarks>
public sealed class OidcBrowserSession : IDisposable
{
    private const int MaxRedirects = 10;

    private static readonly Regex FormActionPattern = new(
        "action=\"(?<action>[^\"]+)\"",
        RegexOptions.Compiled
    );

    private static readonly Regex SecureAttributePattern = new(
        @";\s*Secure\s*(?=;|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase
    );

    private readonly HttpClient _client;
    private readonly CookieContainer _cookies;
    private readonly string _baseUrl;

    private OidcBrowserSession(
        HttpClient client,
        CookieContainer cookies,
        string baseUrl,
        HttpStatusCode landingStatus
    )
    {
        _client = client;
        _cookies = cookies;
        _baseUrl = baseUrl;
        LandingStatus = landingStatus;
    }

    /// <summary>
    /// Status of the response the redirect chain ended on. It is <c>403</c> for a
    /// role the UI policy denies, which is a successful login with an
    /// unsuccessful authorization decision.
    /// </summary>
    public HttpStatusCode LandingStatus { get; }

    public static async Task<OidcBrowserSession> SignInAsync(
        GatewaySettings settings,
        UserSettings user,
        CancellationToken cancellationToken = default
    )
    {
        var baseUrl = settings.Gateway.UiUrl.TrimEnd('/');
        var cookies = new CookieContainer();
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };

        var session = new OidcBrowserSession(client, cookies, baseUrl, HttpStatusCode.OK);

        try
        {
            // First hop is the UI gateway, which redirects to the IdP and ends on
            // Keycloak's login form.
            using var loginPage = await session.GetAsync("/ui", cancellationToken);
            var html = await loginPage.Content.ReadAsStringAsync(cancellationToken);

            var action = FormActionPattern.Match(html);
            if (!action.Success)
            {
                throw new InvalidOperationException(
                    $"No login form was returned from {loginPage.RequestMessage?.RequestUri}. "
                        + $"Status: {loginPage.StatusCode}. The realm or the ui client may be missing."
                );
            }

            var form = new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["username"] = user.Username,
                    ["password"] = user.Password,
                    ["credentialId"] = string.Empty,
                }
            );

            using var landing = await session.SendFormAsync(
                WebUtility.HtmlDecode(action.Groups["action"].Value),
                form,
                cancellationToken
            );

            var landedOn = landing.RequestMessage?.RequestUri?.AbsolutePath ?? string.Empty;
            if (landedOn.Contains("/login-actions/authenticate", StringComparison.Ordinal))
            {
                var body = await landing.Content.ReadAsStringAsync(cancellationToken);
                throw new InvalidOperationException(
                    $"Keycloak did not accept the credentials for '{user.Username}'. "
                        + $"Status: {landing.StatusCode}. Body starts with: {Truncate(body)}"
                );
            }

            var hasSessionCookie = cookies
                .GetCookies(new Uri(baseUrl))
                .Cast<Cookie>()
                .Any(cookie => cookie.Name.StartsWith("agw_oidc", StringComparison.Ordinal));

            if (!hasSessionCookie)
            {
                throw new InvalidOperationException(
                    $"Sign-in for '{user.Username}' finished at {landedOn} without a gateway session cookie."
                );
            }

            return new OidcBrowserSession(client, cookies, baseUrl, landing.StatusCode);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public Task<HttpResponseMessage> GetAsync(
        string path,
        CancellationToken cancellationToken = default
    ) => SendAsync(HttpMethod.Get, $"{_baseUrl}{path}", content: null, cancellationToken);

    public Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? jsonBody = null,
        CancellationToken cancellationToken = default
    )
    {
        HttpContent? content = jsonBody is null
            ? null
            : new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");

        return SendAsync(method, $"{_baseUrl}{path}", content, cancellationToken);
    }

    private Task<HttpResponseMessage> SendFormAsync(
        string url,
        HttpContent content,
        CancellationToken cancellationToken
    ) => SendAsync(HttpMethod.Post, url, content, cancellationToken);

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string url,
        HttpContent? content,
        CancellationToken cancellationToken
    )
    {
        var request = new HttpRequestMessage(method, url) { Content = content };

        for (var hop = 0; ; hop++)
        {
            var cookieHeader = _cookies.GetCookieHeader(request.RequestUri!);
            if (!string.IsNullOrEmpty(cookieHeader))
            {
                request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            }

            var response = await _client.SendAsync(request, cancellationToken);
            StoreCookies(request.RequestUri!, response);

            if (
                hop >= MaxRedirects
                || (int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)
                || response.Headers.Location is null
            )
            {
                return response;
            }

            var location = response.Headers.Location;
            var nextUri = location.IsAbsoluteUri
                ? location
                : new Uri(request.RequestUri!, location);
            var nextMethod = response.StatusCode is HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect
                ? request.Method
                : HttpMethod.Get;

            response.Dispose();
            request = new HttpRequestMessage(nextMethod, nextUri);
        }
    }

    private void StoreCookies(Uri uri, HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var headers))
        {
            return;
        }

        foreach (var header in headers)
        {
            try
            {
                _cookies.SetCookies(uri, SecureAttributePattern.Replace(header, string.Empty));
            }
            catch (CookieException)
            {
                // A malformed cookie must not fail the sign-in; the assertions
                // later make a missing session visible.
            }
        }
    }

    private static string Truncate(string value) => value.Length <= 200 ? value : value[..200];

    public void Dispose() => _client.Dispose();
}
