using System.Security.Claims;

namespace EAGM.Api.Security;

/// <summary>Role names as stored (upper-cased) in UserManageMent.Role.</summary>
public static class Roles
{
    public const string Admin = "ADMIN";
    public const string Shareholder = "SHAREHOLDER";
    public const string NonShareholder = "NON-SHAREHOLDER";
    public const string BoardMember = "BOARDMEMBER";
    public const string Proxy = "PROXY";
    public const string Director = "DIRECTOR";
}

public static class Policies
{
    public const string Admin = "AdminOnly";
}

public static class EagmClaims
{
    public const string UserRecordId = "eagm:user_id";
    public const string FullName = "eagm:full_name";
    public const string Email = "eagm:email";
    public const string Token = "eagm:token";
}

public static class ClaimsPrincipalExtensions
{
    /// <summary>The login name (UserManageMent.UserId) resolved from the token.</summary>
    public static string Username(this ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.Name) ?? throw new InvalidOperationException("No authenticated user.");

    /// <summary>The upper-cased role resolved from the token.</summary>
    public static string Role(this ClaimsPrincipal user) =>
        (user.FindFirstValue(ClaimTypes.Role) ?? string.Empty).ToUpperInvariant();

    public static string? Token(this ClaimsPrincipal user) => user.FindFirstValue(EagmClaims.Token);
}
