using System.ComponentModel.DataAnnotations;
using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using EAGM.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers.Admin;

/// <param name="Registers">Companies a BOARDMEMBER may see; required (at least one) for that role.</param>
public sealed record CreateUserRequest(
    [Required] string Username, [Required] string FullName, [Required] string Role,
    string? Email, string? NationalId, bool Locked = false, List<string>? Registers = null);

/// <param name="Role">New role; leave empty to keep the current one.</param>
/// <param name="RenewPassword">Reset the password to the default and email it to the user.</param>
/// <param name="Registers">Replaces the user's register permissions (BOARDMEMBER). Null leaves them unchanged.</param>
public sealed record UpdateUserRequest(
    [Required] string FullName, string? Role, string? Email, string? NationalId, bool Locked = false,
    bool RenewPassword = false, List<string>? Registers = null);

/// <summary>Replaces Admin/UserAdminManagement.aspx.</summary>
[Route("api/admin/users")]
[Authorize(Policy = Policies.Admin)]
public sealed class AdminUsersController(
    IDbConnectionFactory db,
    LoginParametersService loginParameters,
    NotificationService notifications,
    TokenService tokens) : ApiControllerBase
{
    [HttpGet("roles")]
    public async Task<IActionResult> RolesList()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("SELECT * FROM MASTER_ROLES ORDER BY RoleName", ct: Ct)));
    }

    /// <summary>Registers (companies) a board member can be given access to.</summary>
    [HttpGet("registers")]
    public async Task<IActionResult> Registers()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var ks = await db.OpenKsharesAsync(Ct))
            foreach (var c in await ks.QueryAsync<string>(Cmd("SELECT DISTINCT Company FROM para_company", ct: Ct)))
                if (!string.IsNullOrWhiteSpace(c)) names.Add(c.Trim());
        await using (var cn = await db.OpenEagmAsync(Ct))
            foreach (var c in await cn.QueryAsync<string>(Cmd("SELECT DISTINCT company FROM all_agms", ct: Ct)))
                if (!string.IsNullOrWhiteSpace(c)) names.Add(c.Trim());
        return Ok(names);
    }

    /// <summary>Users whose username or name matches.</summary>
    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] string? search)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT DISTINCT UserId, [name] AS namess, [Role] FROM usermanagement
            WHERE ISNULL(UserId, '') + ' ' + ISNULL([name], '') LIKE '%' + @search + '%' ORDER BY UserId
            """, new { search = (search ?? "").Trim() }, Ct)));
    }

    /// <summary>A user's details (no password hash) and register permissions.</summary>
    [HttpGet("{username}")]
    public async Task<IActionResult> Get(string username)
    {
        var p = await loginParameters.GetAsync(Ct);
        await using var cn = await db.OpenEagmAsync(Ct);
        var user = await cn.QueryFirstOrDefaultAsync(Cmd("""
            SELECT ID, UserId, [Role], [name], Email, Mobile, NationalID, Shareholder, DateCreated, passwordUpdateDate,
                   CONVERT(bit, CASE WHEN ISNULL(TRY_CONVERT(int, lock), 0) >= @max THEN 1 ELSE 0 END) AS Locked
            FROM usermanagement WHERE UserId = @username
            """, new { username, max = p.LockMaxCount }, Ct));
        if (user is null) return Fail("User not found.", 404);
        var registers = await cn.QueryAsync<string>(Cmd(
            "SELECT DISTINCT Register FROM registerPermissions WHERE userId = @username ORDER BY Register", new { username }, Ct));
        return Ok(new { user, registers });
    }

    /// <summary>Creates a login with the default password and emails the details to the user.</summary>
    [HttpPost]
    public async Task<IActionResult> Create(CreateUserRequest req)
    {
        var p = await loginParameters.GetAsync(Ct);
        var username = req.Username.Trim().Replace("'", "").Replace(" ", "");
        var role = req.Role.Trim().ToUpperInvariant();
        if (username.Length < p.MinUsernameLength) return Fail($"No. of characters for username should be greater than {p.MinUsernameLength}");
        if (username.Length > p.MaxUsernameLength) return Fail($"No. of characters for username should be less than {p.MaxUsernameLength}");
        var registers = CleanRegisters(req.Registers);
        if (role == Roles.BoardMember && registers.Count == 0) return Fail("Select Register(s)");

        await using var cn = await db.OpenEagmAsync(Ct);
        if (await cn.ExecuteScalarAsync<int>(Cmd("SELECT COUNT(1) FROM UserManageMent WHERE UserId = @username", new { username }, Ct)) > 0)
            return Fail("User already exists", 409);

        await using var tx = cn.BeginTransaction();
        await cn.ExecuteAsync(Cmd("""
            INSERT INTO UserManageMent (UserId, Role, Name, dept, DateCreated, Lock, Email, Branch, Password, NationalID, active, BatchPermission, unpay, cheqrpl)
            VALUES (@username, @role, @name, '', GETDATE(), @lock, @email, '', @hash, @nationalId, 1, 1, 1, 1);
            INSERT INTO permissions ([userid], [permission], [SystemName]) VALUES (@username, 1, 'AGM');
            """, new
        {
            username,
            role,
            name = req.FullName.Trim(),
            @lock = req.Locked ? 1 : 0,
            email = req.Email ?? "",
            hash = PasswordHasher.Hash(p.DefaultPassword),
            nationalId = req.NationalId ?? "",
        }, Ct, tx));
        await cn.ExecuteAsync(Cmd("""
            INSERT INTO registerPermissions (userid, Register, PermissionGrantedBy, PermissionDate) VALUES (@username, @register, @by, GETDATE())
            """, registers.Select(register => new { username, register, by = CurrentUsername }), Ct, tx));
        await tx.CommitAsync(Ct);

        if (!string.IsNullOrWhiteSpace(req.Email))
            await notifications.QueueAsync($"Login Account: {username} Password: {p.DefaultPassword}", "Email", req.Email, CurrentUsername, "Login Account", "", Ct);
        return Ok(new { message = "New user saved successfully", username });
    }

    /// <summary>
    /// Updates a user. Locking sets the lock counter past the limit and revokes the user's API tokens;
    /// RenewPassword resets to the default password (also revoking tokens) and emails it.
    /// </summary>
    [HttpPut("{username}")]
    public async Task<IActionResult> Update(string username, UpdateUserRequest req)
    {
        var p = await loginParameters.GetAsync(Ct);
        var role = string.IsNullOrWhiteSpace(req.Role) ? null : req.Role.Trim().ToUpperInvariant();
        var registers = req.Registers is null ? null : CleanRegisters(req.Registers);
        if (role == Roles.BoardMember && registers is { Count: 0 }) return Fail("Select Register(s)");

        await using var cn = await db.OpenEagmAsync(Ct);
        await using var tx = cn.BeginTransaction();
        var lockValue = req.Locked ? p.LockMaxCount + 1 : 0;
        var auditText = $"update usermanagement set role={role ?? "(unchanged)"}, Name={req.FullName.Trim()}, Lock={lockValue}, Email={req.Email}, NationalID={req.NationalId} where UserId={username} (API)";
        var n = await cn.ExecuteAsync(Cmd("""
            UPDATE usermanagement SET [role] = ISNULL(@role, [role]), Branch = '', [Name] = @name, Lock = @lock, Email = @email, NationalID = @nationalId
            WHERE UserId = @username;
            """, new { role, name = req.FullName.Trim(), @lock = lockValue, email = req.Email ?? "", nationalId = req.NationalId ?? "", username }, Ct, tx));
        if (n == 0) return Fail("User not found.", 404);

        await cn.ExecuteAsync(Cmd("""
            INSERT INTO UserManagementAudit (AuthDate, AuthBy, AuditStatus, NewPassword, UpdateBy, UpdateQuery, UserId, Name)
            VALUES (GETDATE(), @by, 1, @newPassword, @by, @auditText, @username, @name)
            """, new { by = CurrentUsername, newPassword = req.RenewPassword ? 1 : 0, auditText, username, name = req.FullName.Trim() }, Ct, tx));

        if (req.RenewPassword)
            await cn.ExecuteAsync(Cmd("UPDATE usermanagement SET Password = @hash WHERE UserId = @username",
                new { hash = PasswordHasher.Hash(p.DefaultPassword), username }, Ct, tx));

        if (registers is not null)
        {
            await cn.ExecuteAsync(Cmd("DELETE FROM registerPermissions WHERE userid = @username AND Register NOT IN @registers",
                new { username, registers = registers.DefaultIfEmpty("\u0000").ToList() }, Ct, tx));
            await cn.ExecuteAsync(Cmd("""
                IF NOT EXISTS (SELECT 1 FROM registerPermissions WHERE userid = @username AND Register = @register)
                    INSERT INTO registerPermissions (userid, Register, PermissionGrantedBy, PermissionDate) VALUES (@username, @register, @by, GETDATE())
                """, registers.Select(register => new { username, register, by = CurrentUsername }), Ct, tx));
        }
        await tx.CommitAsync(Ct);

        if (req.Locked || req.RenewPassword) await tokens.RevokeAllAsync(username, Ct);
        if (req.RenewPassword && !string.IsNullOrWhiteSpace(req.Email))
            await notifications.QueueAsync($"Login Account: {username} Password: {p.DefaultPassword}", "Email", req.Email, CurrentUsername, "Password Renewal", "", Ct);
        return Done("User updated successfully");
    }

    private static List<string> CleanRegisters(List<string>? registers) =>
        (registers ?? []).Select(r => r.Trim()).Where(r => r != "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
