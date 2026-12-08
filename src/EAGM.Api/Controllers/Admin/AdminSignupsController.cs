using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using EAGM.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers.Admin;

public sealed record SignupDecision(string? Comment);
public sealed record SelectHolderRequest(string Shareholder, string Names);

/// <summary>Replaces Admin/ApproveSignups.aspx.</summary>
[Route("api/admin/signups")]
[Authorize(Policy = Policies.Admin)]
public sealed class AdminSignupsController(IDbConnectionFactory db, NotificationService notifications, IConfiguration config) : ApiControllerBase
{
    /// <summary>Sign-ups waiting for approval.</summary>
    [HttpGet]
    public async Task<IActionResult> Pending()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT ID, Forenames, Surname, Email, Shareholder, IDNumber, FORMAT(DateCreated, 'dd MMM yyyy', 'en-US') AS DateCreated,
                   CLIENT_IP_ADDRESS, CLIENT_MACH_NAME, PAGE_URL, PAGE_NAME, BROWSER, Location, Source, Mobile, UserType,
                   PreferredUsername, CONVERT(bit, ISNULL(CorrectHolderUpdated, 0)) AS CorrectHolderUpdated
            FROM SignUps WHERE ISNULL(Authorize, 0) = 0 ORDER BY ID ASC
            """, ct: Ct)));
    }

    /// <summary>Register entries (Kshares Names and eAGM master) that match the sign-up's member number.</summary>
    [HttpGet("{id}/matches")]
    public async Task<IActionResult> Matches(long id)
    {
        var shareholder = await GetSignupShareholderAsync(id);
        if (shareholder is null) return Fail("Sign-up not found.", 404);
        return Ok(await FindMatchesAsync(shareholder));
    }

    /// <summary>Sets which register entry a sign-up belongs to when the member number matched more than one.</summary>
    [HttpPost("{id}/select-holder")]
    public async Task<IActionResult> SelectHolder(long id, SelectHolderRequest req)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var n = await cn.ExecuteAsync(Cmd(
            "UPDATE SignUps SET Surname = @Names, Shareholder = @Shareholder, CorrectHolderUpdated = 1 WHERE ID = @id",
            new { req.Names, req.Shareholder, id }, Ct));
        return n == 0 ? Fail("Sign-up not found.", 404) : Done("Shareholder selected.");
    }

    /// <summary>
    /// Approves a sign-up: creates the UserManageMent login and emails the user. If the member number
    /// matched several register entries, choose one with select-holder first (409 is returned with the matches).
    /// </summary>
    [HttpPost("{id}/approve")]
    public async Task<IActionResult> Approve(long id, SignupDecision req)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var s = await cn.QueryFirstOrDefaultAsync(Cmd(
            "SELECT * FROM SignUps WHERE ID = @id AND ISNULL(Authorize, 0) = 0", new { id }, Ct));
        if (s is null) return Fail("Pending sign-up not found.", 404);
        var su = (IDictionary<string, object?>)s;
        string Col(string k) => su.TryGetValue(k, out var v) && v is not null and not DBNull ? Convert.ToString(v)!.Trim() : "";

        var shareholder = Col("Shareholder");
        if (shareholder != "" && shareholder != "0")
        {
            var matches = await FindMatchesAsync(shareholder);
            if (matches.Count > 1 && Col("CorrectHolderUpdated") is not ("1" or "True"))
                return StatusCode(409, new { message = "More than one register entry matches this member number. Choose one with select-holder first.", matches });
        }

        var username = Col("PreferredUsername");
        var exists = await cn.ExecuteScalarAsync<int>(Cmd("SELECT COUNT(1) FROM UserManageMent WHERE UserId = @username", new { username }, Ct));
        if (exists > 0) return Fail($"A login named '{username}' already exists.", 409);

        await using var tx = cn.BeginTransaction();
        await cn.ExecuteAsync(Cmd("""
            UPDATE SignUps SET Authorize = 1, DateProcessed = GETDATE(), ProcessedBy = @by, Comment = @comment WHERE ID = @id;
            INSERT INTO UserManageMent ([UserId], [Role], [name], [passwordUpdateDate], [Password], [Email], [Mobile], [dept], [Shareholder], [NationalID])
            VALUES (@username, @role, @name, GETDATE(), @hash, @email, @mobile, @dept, @shareholder, @nationalId);
            """, new
        {
            by = CurrentUsername,
            comment = req.Comment ?? "",
            id,
            username,
            role = Col("UserType").ToUpperInvariant(),
            name = Col("Surname"),
            hash = PasswordHasher.Hash(Col("Password")),
            email = Col("Email"),
            mobile = Col("Mobile"),
            dept = Col("Forenames"),
            shareholder = shareholder == "" ? "0" : shareholder,
            nationalId = Col("IDNumber"),
        }, Ct, tx));
        await tx.CommitAsync(Ct);

        var loginUrl = config["App:LoginUrl"] ?? "";
        var message = "Your Account has been authorized successfully, you can proceed to login to eAGM portal and attend meeting online"
            + Environment.NewLine + Environment.NewLine
            + $"System Link: {loginUrl}" + Environment.NewLine
            + $"Username: {username}" + Environment.NewLine
            + $"Password: {Col("Password")}" + Environment.NewLine + Environment.NewLine
            + "Regards";
        await notifications.QueueAsync(message, "Email", Col("Email"), CurrentUsername, "e-AGM Account approval", "", Ct);

        return Done("Approved Successfully");
    }

    /// <summary>Rejects a sign-up (a comment is required) and emails the user.</summary>
    [HttpPost("{id}/reject")]
    public async Task<IActionResult> Reject(long id, SignupDecision req)
    {
        if (string.IsNullOrWhiteSpace(req.Comment)) return Fail("Enter Rejection reason");

        await using var cn = await db.OpenEagmAsync(Ct);
        var email = await cn.QueryFirstOrDefaultAsync<string?>(Cmd("""
            DECLARE @n int;
            UPDATE SignUps SET Authorize = 3, Comment = @comment, DateProcessed = GETDATE(), ProcessedBy = @by
            WHERE ID = @id AND ISNULL(Authorize, 0) = 0;
            SET @n = @@ROWCOUNT;
            SELECT Email FROM SignUps WHERE ID = @id AND @n > 0;
            """, new { comment = req.Comment, by = CurrentUsername, id }, Ct));
        if (email is null) return Fail("Pending sign-up not found.", 404);

        var message = "Your Account has been rejected, check Authorizer comments below"
            + Environment.NewLine + Environment.NewLine + "Comments: " + req.Comment
            + Environment.NewLine + Environment.NewLine + "Regards";
        await notifications.QueueAsync(message, "Email", email, CurrentUsername, "eAGM Account rejection", "", Ct);
        return Done("Rejected Successfully");
    }

    private async Task<string?> GetSignupShareholderAsync(long id)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return await cn.QueryFirstOrDefaultAsync<string?>(Cmd(
            "SELECT CONVERT(nvarchar(50), Shareholder) FROM SignUps WHERE ID = @id", new { id }, Ct));
    }

    private async Task<List<HolderMatch>> FindMatchesAsync(string shareholder)
    {
        if (!decimal.TryParse(shareholder, out var h)) return [];
        await using var ks = await db.OpenKsharesAsync(Ct);
        await using var cn = await db.OpenEagmAsync(Ct);
        var fromKshares = await ks.QueryAsync<HolderMatch>(Cmd("""
            SELECT DISTINCT CONVERT(nvarchar(50), A.shareholder) AS Shareholder, ISNULL(A.surname, '') + ' ' + ISNULL(A.forenames, '') AS DispNames
            FROM Names A WHERE ABS(A.SHAREHOLDER) = ABS(@h)
            """, new { h }, Ct));
        var fromEagm = await cn.QueryAsync<HolderMatch>(Cmd("""
            SELECT DISTINCT CONVERT(nvarchar(50), B.shareholder) AS Shareholder, ISNULL(B.surname, '') + ' ' + ISNULL(B.forenames, '') AS DispNames
            FROM [MASTER] B WHERE ABS(B.SHAREHOLDER) = ABS(@h)
            """, new { h }, Ct));
        return fromKshares.Concat(fromEagm).DistinctBy(m => (m.Shareholder, m.DispNames.Trim())).ToList();
    }

    public sealed class HolderMatch
    {
        public string Shareholder { get; set; } = "";
        public string DispNames { get; set; } = "";
    }
}
