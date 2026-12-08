using Dapper;
using EAGM.Api.Data;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Services;

/// <summary>The latest row of LoginParameters, with the same fallbacks the old pages used.</summary>
public sealed record LoginParameters(
    int LockMaxCount,
    int PasswordExpiry,
    int MinPasswordLength,
    int MaxPasswordLength,
    string DefaultPassword,
    int MinUsernameLength,
    int MaxUsernameLength,
    int LoginTimeout);

public sealed class LoginParametersService(IDbConnectionFactory db)
{
    public async Task<LoginParameters> GetAsync(CancellationToken ct)
    {
        await using var cn = await db.OpenEagmAsync(ct);
        var row = (IDictionary<string, object?>?)await cn.QueryFirstOrDefaultAsync(
            Cmd("SELECT TOP 1 * FROM LoginParameters ORDER BY id DESC", ct: ct));

        return new LoginParameters(
            LockMaxCount: Int(row, "LockMaxCount", 3),
            PasswordExpiry: Int(row, "PasswordExpiry", 30),
            MinPasswordLength: Int(row, "MinPasswordLength", 8),
            MaxPasswordLength: Int(row, "MaxPasswordLength", 20),
            DefaultPassword: Str(row, "DefaultPassword", "password1234"),
            MinUsernameLength: Int(row, "MinUsernameLength", 5),
            MaxUsernameLength: Int(row, "MaxUsernameLength", 30),
            LoginTimeout: Int(row, "LoginTimeout", 30));
    }

    /// <summary>Human readable password policy (same text as the old change-password page).</summary>
    public async Task<string?> GetPolicyTextAsync(CancellationToken ct)
    {
        await using var cn = await db.OpenEagmAsync(ct);
        return await cn.QueryFirstOrDefaultAsync<string?>(Cmd("""
            SELECT TOP 1 'Min. Password Length: ' + CONVERT(nvarchar, MinPasswordLength)
                 + ', Max. Password Length: ' + CONVERT(nvarchar, MaxPasswordLength)
                 + ', Min. Number of Numeric characters: ' + CONVERT(nvarchar, MinPassNumeric)
                 + ', Min. Number of Special characters: ' + CONVERT(nvarchar, MinPassSpecialChars)
                 + ', Min. Number of Aphabet characters: ' + CONVERT(nvarchar, MinPassAlphabetic)
                 + ', Min. Number of Uppercase characters: ' + CONVERT(nvarchar, MinUpperCaseAlpha)
                 + ', Min. Number of Lowercase characters: ' + CONVERT(nvarchar, MinLoweCaseAlpha)
            FROM LoginParameters ORDER BY id DESC
            """, ct: ct));
    }

    private static int Int(IDictionary<string, object?>? row, string key, int fallback)
    {
        if (row is null || !row.TryGetValue(key, out var v) || v is null || v is DBNull) return fallback;
        return int.TryParse(Convert.ToString(v), out var i) ? i : fallback;
    }

    private static string Str(IDictionary<string, object?>? row, string key, string fallback)
    {
        if (row is null || !row.TryGetValue(key, out var v) || v is null || v is DBNull) return fallback;
        return Convert.ToString(v) ?? fallback;
    }
}
