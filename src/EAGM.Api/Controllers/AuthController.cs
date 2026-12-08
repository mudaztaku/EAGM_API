using System.Text.RegularExpressions;
using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Models;
using EAGM.Api.Security;
using EAGM.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers;

/// <summary>Replaces Login.aspx, SignUp.aspx and changepassword.aspx.</summary>
[Route("api/auth")]
public sealed partial class AuthController(
    IDbConnectionFactory db,
    TokenService tokens,
    LoginParametersService loginParameters,
    AuditService audit,
    NotificationService notifications) : ApiControllerBase
{
    private sealed class LoginUserRow
    {
        public long Id { get; set; }
        public string UserId { get; set; } = "";
        public string? Password { get; set; }
        public string Role { get; set; } = "";
        public string? Name { get; set; }
        public string? Email { get; set; }
        public string? Mobile { get; set; }
        public string? Shareholder { get; set; }
        public string? NationalId { get; set; }
        public string? Department { get; set; }
    }

    private const string SelectUserSql = """
        SELECT TOP 1 CONVERT(bigint, id) AS Id, UserId, Password,
               UPPER(LTRIM(RTRIM(ISNULL(Role, '')))) AS Role, name AS Name, Email, Mobile,
               CONVERT(nvarchar(50), Shareholder) AS Shareholder, NationalID AS NationalId, dept AS Department
        FROM usermanagement WHERE userid = @username
        """;

    /// <summary>
    /// Checks the username/password the same way Login.aspx did (lock-out counter, default-password check),
    /// then creates a token, stores it in ApiTokens and returns it. Send it on every other request as
    /// "Authorization: Bearer {token}".
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType<LoginResponse>(200)]
    [ProducesResponseType<LoginFailure>(401)]
    [ProducesResponseType<LoginFailure>(403)]
    public async Task<IActionResult> Login(LoginRequest req)
    {
        var username = req.Username.Trim();
        var p = await loginParameters.GetAsync(Ct);
        await using var cn = await db.OpenEagmAsync(Ct);

        if (await IsLockedAsync(cn, username, p.LockMaxCount))
            return StatusCode(403, new LoginFailure("Your Account has been locked, Please Contact your system Administrator"));

        var user = await cn.QueryFirstOrDefaultAsync<LoginUserRow>(Cmd(SelectUserSql, new { username }, Ct));
        if (user is null)
        {
            var pending = await cn.QueryFirstOrDefaultAsync<int?>(Cmd(
                "SELECT TOP 1 ISNULL(Authorize, 0) FROM SignUps WHERE PreferredUsername = @username",
                new { username }, Ct));
            return Unauthorized(new LoginFailure(pending == 0
                ? "Your account is still pending verification and authorisation"
                : "Invalid user name"));
        }

        if (!PasswordHasher.Verify(req.Password, user.Password))
        {
            var lockCount = await cn.QuerySingleAsync<int>(Cmd("""
                UPDATE usermanagement SET lock = ISNULL(TRY_CONVERT(int, lock), 0) + 1 WHERE userid = @username;
                SELECT TOP 1 ISNULL(TRY_CONVERT(int, lock), 0) FROM usermanagement WHERE userid = @username;
                """, new { username }, Ct));
            var remaining = Math.Max(p.LockMaxCount - lockCount, 0);
            return remaining == 0
                ? StatusCode(403, new LoginFailure("Your Account has been locked, Please Contact your system Administrator", 0))
                : Unauthorized(new LoginFailure("Invalid password", remaining));
        }

        await cn.ExecuteAsync(Cmd("UPDATE usermanagement SET lock = 0 WHERE userid = @username", new { username }, Ct));

        if (req.Password.Trim() == p.DefaultPassword)
            return StatusCode(403, new LoginFailure("Please renew your password", MustChangePassword: true));

        var token = await tokens.CreateAsync(user.UserId, Ct);
        await audit.LogLoginAsync(HttpContext, user.Id, user.UserId, user.Name, Ct);

        return Ok(new LoginResponse(token, "Bearer", ToProfile(user)));
    }

    /// <summary>Returns the user the request's token belongs to.</summary>
    [HttpGet("me")]
    [ProducesResponseType<UserProfile>(200)]
    public async Task<IActionResult> Me()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var user = await cn.QueryFirstOrDefaultAsync<LoginUserRow>(Cmd(SelectUserSql, new { username = CurrentUsername }, Ct));
        return user is null ? Fail("User not found.", 404) : Ok(ToProfile(user));
    }

    /// <summary>Admin: find the user that owns any token.</summary>
    [HttpGet("users/by-token")]
    [Authorize(Policy = Policies.Admin)]
    [ProducesResponseType<UserProfile>(200)]
    public async Task<IActionResult> FindUserByToken([FromQuery] string token)
    {
        var owner = await tokens.FindUserByTokenAsync(token, Ct);
        if (owner is null) return Fail("Token not found.", 404);
        return Ok(new UserProfile(owner.Id, owner.UserId, owner.Name, owner.Role, owner.Email, owner.Mobile,
            owner.Shareholder, owner.NationalId, owner.Department));
    }

    /// <summary>Deletes the request's token from ApiTokens.</summary>
    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        var token = User.Token();
        if (token is not null) await tokens.RevokeAsync(token, Ct);
        return Done("Logged out.");
    }

    /// <summary>Password policy text from LoginParameters.</summary>
    [HttpGet("password-policy")]
    [AllowAnonymous]
    public async Task<IActionResult> PasswordPolicy() =>
        Ok(new { policy = await loginParameters.GetPolicyTextAsync(Ct) });

    /// <summary>
    /// Replaces changepassword.aspx. Anonymous because a user still on the default password
    /// is not given a token until they change it. All the user's existing tokens are revoked.
    /// </summary>
    [HttpPost("change-password")]
    [AllowAnonymous]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest req)
    {
        var username = req.Username.Trim();
        var p = await loginParameters.GetAsync(Ct);
        await using var cn = await db.OpenEagmAsync(Ct);

        if (await IsLockedAsync(cn, username, p.LockMaxCount))
            return Fail("Your Account has been locked, Please Contact your system Administrator", 403);

        var user = await cn.QueryFirstOrDefaultAsync<LoginUserRow>(Cmd(SelectUserSql, new { username }, Ct));
        if (user is null || !PasswordHasher.Verify(req.OldPassword, user.Password))
            return Fail("Wrong PassWord Or UserId Please Try It Again", 401);
        if (string.IsNullOrEmpty(req.NewPassword))
            return Fail("Enter new password");
        if (req.NewPassword != req.ConfirmPassword)
            return Fail("New password mismatch");
        if (req.NewPassword.Length < p.MinPasswordLength)
            return Fail($"Minimum Password length is {p.MinPasswordLength}");
        if (req.NewPassword.Length > p.MaxPasswordLength)
            return Fail($"Maximum Password length is {p.MaxPasswordLength}");
        if (req.NewPassword.Trim() == p.DefaultPassword)
            return Fail("New password cannot be the default password");

        await cn.ExecuteAsync(Cmd(
            "UPDATE usermanagement SET Password = @hash, passwordUpdateDate = GETDATE() WHERE userid = @username",
            new { hash = PasswordHasher.Hash(req.NewPassword), username }, Ct));
        await tokens.RevokeAllAsync(user.UserId, Ct);

        return Done("Password succesfully changed");
    }

    /// <summary>
    /// Replaces SignUp.aspx: validates the request and queues it in SignUps for an admin to approve
    /// (POST /api/admin/signups/{id}/approve creates the UserManageMent login).
    /// </summary>
    [HttpPost("signup")]
    [AllowAnonymous]
    public async Task<IActionResult> SignUp(SignUpRequest req)
    {
        var p = await loginParameters.GetAsync(Ct);
        var email = req.Email.Trim().Replace("'", "");
        var shareholderInput = (req.ShareholderNumber ?? "").Trim();
        var password = req.Password.Trim();
        var idNumber = req.IdNumber.Trim();
        var preferredUsername = req.PreferredUsername.Trim();
        var mobile = (req.MobileNumber ?? "").Trim().Replace(" ", "");
        var userType = req.UserType.Trim();

        if (password == "") return Fail("Enter Password");
        if (password != req.ConfirmPassword.Trim()) return Fail("Passwords must match");
        if (password.Contains(' ')) return Fail("Password should not contain space");
        if (password.Length < p.MinPasswordLength) return Fail($"Minimum Password length is {p.MinPasswordLength}");
        if (password.Length > p.MaxPasswordLength) return Fail($"Maximum Password length is {p.MaxPasswordLength}");
        if (!AlphaNumeric().IsMatch(preferredUsername)) return Fail("Preffered Username should not contain special characters");
        if (idNumber == "") return Fail("Enter ID Number");
        if (email == "") return Fail("Email is Required");

        await using var cn = await db.OpenEagmAsync(Ct);
        await using var ks = await db.OpenKsharesAsync(Ct);

        var usernameTaken = await cn.ExecuteScalarAsync<int>(Cmd("""
            SELECT COUNT(1) FROM (
                SELECT A.UserId FROM UserManageMent A WHERE A.UserId = @u
                UNION SELECT B.UserId FROM UserManagementAudit B WHERE B.UserId = @u
                UNION SELECT C.PreferredUsername FROM SignUps C WHERE C.PreferredUsername = @u AND C.Authorize IN (0, 1)
            ) x
            """, new { u = preferredUsername }, Ct));
        if (usernameTaken > 0) return Fail("Preffered Username already exists, choose another one");

        var idTaken = await cn.ExecuteScalarAsync<int>(Cmd("""
            SELECT COUNT(1) FROM (
                SELECT C.IDNumber FROM SignUps C WHERE C.IDNumber = @id AND C.Authorize IN (0, 1)
                UNION SELECT g.NationalID FROM UserManageMent g WHERE g.NationalID = @id
            ) x
            """, new { id = idNumber }, Ct));
        if (idTaken > 0) return Fail("ID Number already exists");

        var emailOk = await cn.ExecuteScalarAsync<int>(Cmd(
            "SELECT CASE WHEN @e LIKE '[a-z,0-9,_,-]%@[a-z,0-9,_,-]%.[a-z][a-z]%' THEN 1 ELSE 0 END",
            new { e = email }, Ct));
        if (emailOk != 1) return Fail("Email should be in correct format");

        string role, surname, forenames, shareholder;
        if (userType.Equals("Shareholder", StringComparison.OrdinalIgnoreCase))
        {
            if (shareholderInput == "") return Fail("Member number is Required");
            if (!long.TryParse(shareholderInput, out var holderNo)) return Fail("Enter Numeric value for Member Number");

            var inKshares = await ks.ExecuteScalarAsync<long?>(Cmd(
                "SELECT TOP 1 CONVERT(bigint, A.SHAREHOLDER) FROM Names A WHERE ABS(A.SHAREHOLDER) = ABS(@h)", new { h = holderNo }, Ct));
            var inEagm = await cn.ExecuteScalarAsync<int>(Cmd(
                "SELECT COUNT(1) FROM [MASTER] B WHERE ABS(B.SHAREHOLDER) = ABS(@h)", new { h = holderNo }, Ct));
            if (inKshares is null && inEagm == 0) return Fail("Member number does not exist");

            var alreadyRegistered = await cn.ExecuteScalarAsync<int>(Cmd("""
                SELECT COUNT(1) FROM (
                    SELECT B.shareholder FROM SignUps B
                    WHERE ABS(B.Shareholder) = ABS(@h) AND B.IDNumber = @id AND ISNULL(B.Authorize, 0) IN (0, 1)
                    UNION SELECT A.shareholder FROM UserManageMent A
                    WHERE ABS(A.Shareholder) = ABS(@h) AND A.NationalID = @id
                ) x
                """, new { h = holderNo, id = idNumber }, Ct));
            if (alreadyRegistered > 0) return Fail("Member number already registered");

            var actual = inKshares ?? holderNo;
            shareholder = actual.ToString();
            surname = await ks.ExecuteScalarAsync<string?>(Cmd(
                "SELECT TOP 1 ISNULL(A.Surname, '') + ' ' + ISNULL(A.Forenames, '') FROM Names A WHERE ABS(A.SHAREHOLDER) = ABS(@h)",
                new { h = actual }, Ct))
                ?? await cn.ExecuteScalarAsync<string?>(Cmd(
                "SELECT TOP 1 ISNULL(A.Surname, '') + ' ' + ISNULL(A.Forenames, '') FROM [master] A WHERE ABS(A.SHAREHOLDER) = ABS(@h)",
                new { h = actual }, Ct))
                ?? " ";
            forenames = "";
            role = "SHAREHOLDER";
        }
        else
        {
            if (string.IsNullOrWhiteSpace(req.FullNames)) return Fail("Enter fullnames");
            if (string.IsNullOrWhiteSpace(req.Company)) return Fail("Enter Company");
            surname = req.FullNames.Trim().Replace("'", "");
            forenames = req.Company.Trim().Replace("'", "");
            shareholder = "0";
            role = userType.ToUpperInvariant();
        }

        // The old admin approval page executes SignUps.UpdateQuery, so keep writing it (values escaped).
        // POST /api/admin/signups/{id}/approve does not run it; it builds a parameterised insert instead.
        static string Q(string s) => s.Replace("'", "''");
        var updateQuery =
            "INSERT INTO UserManageMent([UserId], [Role], [name],[passwordUpdateDate], [Password],[Email],[Mobile],[dept],[Shareholder],[NationalID])" +
            $"VALUES('{Q(preferredUsername)}','{Q(role)}','{Q(surname)}',getdate(),'{PasswordHasher.Hash(password)}','{Q(email)}','{Q(mobile)}','{Q(forenames)}','{Q(shareholder)}','{Q(idNumber)}')";

        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "";
        await cn.ExecuteAsync(Cmd("""
            INSERT INTO SignUps([Source],[PreferredUsername],[Forenames],[Surname],[Email],[Shareholder],[Password],[IDNumber],
                                [CLIENT_IP_ADDRESS],[CLIENT_MACH_NAME],[PAGE_URL],[PAGE_NAME],[BROWSER],[SESSION_ID],[Location],
                                [UpdateQuery],[Mobile],[UserType])
            VALUES (@Source,@PreferredUsername,@Forenames,@Surname,@Email,@Shareholder,@Password,@IDNumber,
                    @Ip,@Ip,@PageUrl,'api/auth/signup',@Browser,@SessionId,@Location,@UpdateQuery,@Mobile,@UserType)
            """, new
        {
            Source = "Online",
            PreferredUsername = preferredUsername,
            Forenames = forenames,
            Surname = surname,
            Email = email,
            Shareholder = shareholder,
            Password = password, // stored as the old SignUp page did: it is emailed to the user on approval
            IDNumber = idNumber,
            Ip = ip,
            PageUrl = $"{Request.Scheme}://{Request.Host}{Request.Path}",
            Browser = Request.Headers.UserAgent.ToString(),
            SessionId = HttpContext.TraceIdentifier,
            Location = req.Location ?? "",
            UpdateQuery = updateQuery,
            Mobile = mobile,
            UserType = role,
        }, Ct));

        var adminEmail = await cn.ExecuteScalarAsync<string?>(Cmd(
            "SELECT TOP 1 Email FROM UserManageMent WHERE UserId = 'Admin'", ct: Ct));
        if (!string.IsNullOrWhiteSpace(adminEmail))
            await notifications.QueueAsync($"Approve Sign-up for user: {surname}-{email}, Category: {role}",
                "Email", adminEmail, "", "Approve Sign-up", "", Ct);

        return Done("Sign up successful. Your details have been sent for verification and authorisation within 48 hours");
    }

    private static async Task<bool> IsLockedAsync(System.Data.IDbConnection cn, string username, int max) =>
        await cn.ExecuteScalarAsync<int>(Cmd(
            "SELECT COUNT(1) FROM usermanagement WHERE userid = @username AND ISNULL(TRY_CONVERT(int, lock), 0) >= @max",
            new { username, max })) > 0;

    private static UserProfile ToProfile(LoginUserRow u) =>
        new(u.Id, u.UserId, u.Name, u.Role, u.Email, u.Mobile, u.Shareholder, u.NationalId, u.Department);

    [GeneratedRegex("^[a-zA-Z0-9]+$")]
    private static partial Regex AlphaNumeric();
}
