using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace EAGM.Api.Security;

/// <summary>
/// Authenticates every request by looking its token up in dbo.ApiTokens.
/// The token is read from "Authorization: Bearer {token}" (or the "X-Api-Token" header).
/// The user it belongs to becomes HttpContext.User (name = UserId, role = UserManageMent.Role).
/// </summary>
public sealed class TokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    TokenService tokens)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiToken";
    public const string HeaderName = "X-Api-Token";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = ReadToken(Request);
        if (string.IsNullOrWhiteSpace(token))
            return AuthenticateResult.NoResult();

        var user = await tokens.FindUserByTokenAsync(token, Context.RequestAborted);
        if (user is null)
            return AuthenticateResult.Fail("Invalid token.");

        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, user.UserId),
            new(ClaimTypes.Role, user.Role),
            new(EagmClaims.UserRecordId, user.Id.ToString()),
            new(EagmClaims.FullName, user.Name ?? ""),
            new(EagmClaims.Email, user.Email ?? ""),
            new(EagmClaims.Token, token),
        };
        var identity = new ClaimsIdentity(claims, SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        await Response.WriteAsJsonAsync(new { message = "A valid token is required. Log in at POST /api/auth/login and send it as 'Authorization: Bearer {token}'." });
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        await Response.WriteAsJsonAsync(new { message = "Your role is not allowed to use this endpoint." });
    }

    public static string? ReadToken(HttpRequest request)
    {
        var auth = request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return auth["Bearer ".Length..].Trim();

        var header = request.Headers[HeaderName].ToString();
        return string.IsNullOrWhiteSpace(header) ? null : header.Trim();
    }
}
