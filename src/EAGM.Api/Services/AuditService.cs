using Dapper;
using EAGM.Api.Data;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Services;

/// <summary>
/// Writes to Logindetail (login audit, same columns the old Login page and AdminMaster used)
/// and to CregNotifications (the outbound email/SMS queue used by Notifications.LogNotification).
/// </summary>
public sealed class AuditService(IDbConnectionFactory db, ILogger<AuditService> log)
{
    public async Task LogLoginAsync(HttpContext http, long userRecordId, string username, string? fullName, CancellationToken ct)
    {
        try
        {
            var now = DateTime.Now;
            var ip = http.Connection.RemoteIpAddress?.ToString() ?? "";
            await using var cn = await db.OpenEagmAsync(ct);
            await cn.ExecuteAsync(Cmd("""
                INSERT INTO Logindetail (Userid, [Date], [time], name, eventtype, [Activity], [CLIENT_IP_ADDRESS],
                                         [CLIENT_MACH_NAME], [PAGE_URL], [PAGE_NAME], [BROWSER], [SESSION_ID])
                VALUES (@userid, @date, @time, @name, 'LOG IN', 'LOG IN (API)', @ip, @machine, @url, 'api/auth/login', @browser, @session)
                """,
                new
                {
                    userid = userRecordId.ToString(),
                    date = now.ToString("M/d/yyyy"),
                    time = $"{now.Hour}:{now.Minute}:{now.Second}",
                    name = (fullName ?? "").ToUpperInvariant(),
                    ip,
                    machine = ip,
                    url = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.Path}",
                    browser = http.Request.Headers.UserAgent.ToString(),
                    session = username + now.ToString("ddMMyyyymss"),
                }, ct));
        }
        catch (Exception ex)
        {
            // The old site swallowed audit failures too; never block a login because of it.
            log.LogWarning(ex, "Could not write login audit for {User}", username);
        }
    }
}

public sealed class NotificationService(IDbConnectionFactory db, ILogger<NotificationService> log)
{
    /// <summary>Queues an email/SMS in CregNotifications (same as Notifications.LogNotification).</summary>
    public async Task QueueAsync(string message, string channel, string recipient, string createdBy, string category, string company = "", CancellationToken ct = default)
    {
        try
        {
            await using var cn = await db.OpenEagmAsync(ct);
            await cn.ExecuteAsync(Cmd("""
                INSERT INTO CregNotifications (MessageStr, MessageTo, Recipient, CreatedBy, MessageCategory, Company)
                VALUES (@message, @channel, @recipient, @createdBy, @category, @company)
                """, new { message, channel, recipient, createdBy, category, company }, ct));
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not queue {Category} notification for {Recipient}", category, recipient);
        }
    }
}
