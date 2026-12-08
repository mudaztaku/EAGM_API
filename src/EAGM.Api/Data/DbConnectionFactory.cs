using Dapper;
using System.Data;
using Microsoft.Data.SqlClient;

namespace EAGM.Api.Data;

/// <summary>
/// Opens connections to the two databases the original site used:
/// EAGM_Zim ("connpath" in web.config) and Kshares ("CONKSHARES").
/// </summary>
public interface IDbConnectionFactory
{
    /// <summary>The main eAGM database (all_agms, master, resolutions, Voters, UserManageMent, ApiTokens ...).</summary>
    Task<SqlConnection> OpenEagmAsync(CancellationToken ct = default);

    /// <summary>The share register database (Names, mast, para_company).</summary>
    Task<SqlConnection> OpenKsharesAsync(CancellationToken ct = default);
}

public sealed class SqlConnectionFactory : IDbConnectionFactory
{
    private readonly string _eagm;
    private readonly string _kshares;

    public SqlConnectionFactory(IConfiguration config)
    {
        _eagm = config.GetConnectionString("Eagm")
            ?? throw new InvalidOperationException("ConnectionStrings:Eagm is not configured.");
        _kshares = config.GetConnectionString("Kshares")
            ?? throw new InvalidOperationException("ConnectionStrings:Kshares is not configured.");
    }

    public Task<SqlConnection> OpenEagmAsync(CancellationToken ct = default) => OpenAsync(_eagm, ct);

    public Task<SqlConnection> OpenKsharesAsync(CancellationToken ct = default) => OpenAsync(_kshares, ct);

    private static async Task<SqlConnection> OpenAsync(string cs, CancellationToken ct)
    {
        var cn = new SqlConnection(cs);
        await cn.OpenAsync(ct);
        return cn;
    }
}

public static class DbExtensions
{
    /// <summary>Default command timeout (seconds) used for heavier queries such as reports and meeting setup.</summary>
    public const int LongTimeout = 600;

    public static CommandDefinition Cmd(string sql, object? param = null, CancellationToken ct = default,
        IDbTransaction? tx = null, CommandType type = CommandType.Text, int? timeout = null)
        => new(sql, param, tx, timeout, type, cancellationToken: ct);
}
