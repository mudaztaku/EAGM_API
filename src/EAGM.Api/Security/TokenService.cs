using System.Security.Cryptography;
using Dapper;
using EAGM.Api.Data;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Security;

/// <summary>The user a token belongs to, read from ApiTokens joined to UserManageMent.</summary>
public sealed class TokenUser
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public string Role { get; set; } = "";
    public string? Name { get; set; }
    public string? Email { get; set; }
    public string? Mobile { get; set; }
    public string? Shareholder { get; set; }
    public string? NationalId { get; set; }
    public string? Department { get; set; }
}

/// <summary>Creates, resolves and revokes rows in dbo.ApiTokens (Id identity, Username, Token).</summary>
public sealed class TokenService(IDbConnectionFactory db)
{
    /// <summary>Generates a new random token for the user and stores it in ApiTokens.</summary>
    public async Task<string> CreateAsync(string username, CancellationToken ct)
    {
        var token = Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        await using var cn = await db.OpenEagmAsync(ct);
        await cn.ExecuteAsync(Cmd(
            "INSERT INTO dbo.ApiTokens (Username, Token) VALUES (@username, @token)",
            new { username, token }, ct));
        return token;
    }

    /// <summary>
    /// Finds the user that owns the token. Returns null when the token is unknown,
    /// the user no longer exists, or the account has since been locked.
    /// </summary>
    public async Task<TokenUser?> FindUserByTokenAsync(string token, CancellationToken ct)
    {
        const string sql = """
            SELECT TOP 1
                   CONVERT(bigint, u.id)            AS Id,
                   u.UserId                         AS UserId,
                   UPPER(LTRIM(RTRIM(ISNULL(u.Role, '')))) AS Role,
                   u.name                           AS Name,
                   u.Email                          AS Email,
                   u.Mobile                         AS Mobile,
                   CONVERT(nvarchar(50), u.Shareholder) AS Shareholder,
                   u.NationalID                     AS NationalId,
                   u.dept                           AS Department
            FROM dbo.ApiTokens t
            JOIN dbo.UserManageMent u ON u.UserId = t.Username
            WHERE t.Token = @token
              AND ISNULL(TRY_CONVERT(int, u.lock), 0) < ISNULL((SELECT TOP 1 LockMaxCount FROM LoginParameters ORDER BY id DESC), 3)
            """;
        await using var cn = await db.OpenEagmAsync(ct);
        return await cn.QueryFirstOrDefaultAsync<TokenUser>(Cmd(sql, new { token }, ct));
    }

    public async Task<int> RevokeAsync(string token, CancellationToken ct)
    {
        await using var cn = await db.OpenEagmAsync(ct);
        return await cn.ExecuteAsync(Cmd("DELETE FROM dbo.ApiTokens WHERE Token = @token", new { token }, ct));
    }

    public async Task<int> RevokeAllAsync(string username, CancellationToken ct)
    {
        await using var cn = await db.OpenEagmAsync(ct);
        return await cn.ExecuteAsync(Cmd("DELETE FROM dbo.ApiTokens WHERE Username = @username", new { username }, ct));
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
