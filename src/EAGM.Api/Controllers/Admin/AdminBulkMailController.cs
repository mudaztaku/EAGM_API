using System.ComponentModel.DataAnnotations;
using System.Data;
using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using EAGM.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers.Admin;

public sealed class BulkMailRequest
{
    [Required] public string Subject { get; set; } = "";
    [Required] public string Body { get; set; } = "";
    /// <summary>Batch reference from POST batches; attachments uploaded under it are sent with the mail.</summary>
    [Required] public string BatchRef { get; set; } = "";
    /// <summary>Send to every holder of this company with shares and a valid email. Ignored when File is given.</summary>
    public string? Company { get; set; }
    /// <summary>Optional .xls/.xlsx of recipients: column A shareholder, column B email; the first row is skipped.</summary>
    public IFormFile? File { get; set; }
}

public sealed class BulkMailAttachmentRequest
{
    [Required] public IFormFile File { get; set; } = null!;
}

public sealed record BulkMailDecision([Required] string Subject);

/// <summary>
/// Replaces Admin/SendBulkMail.aspx and Admin/SendBulkMailApproval.aspx.
/// Like the old pages, messages are written to BulkEmaill in the eAGM database, while approval works on
/// BulkEmaill in the Kshares database (see README: the two pages never met in the old system either).
/// </summary>
[Route("api/admin/bulk-mail")]
[Authorize(Policy = Policies.Admin)]
public sealed class AdminBulkMailController(IDbConnectionFactory db, IConfiguration config, IWebHostEnvironment env) : ApiControllerBase
{
    /// <summary>Companies to send to.</summary>
    [HttpGet("companies")]
    public async Task<IActionResult> Companies()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync<string>(Cmd("SELECT DISTINCT company FROM all_agms ORDER BY company", ct: Ct)));
    }

    /// <summary>Starts a batch: returns a new batch reference to attach files to and send with.</summary>
    [HttpPost("batches")]
    public IActionResult NewBatch() =>
        Ok(new { batchRef = $"Batch_{CurrentUsername}{DateTime.Now:ddMMyyyyhhmmtt}" });

    /// <summary>Attachments uploaded for a batch.</summary>
    [HttpGet("batches/{batchRef}/attachments")]
    public async Task<IActionResult> Attachments(string batchRef)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd(
            "SELECT ID, BatchRef, DocumentName FROM BulkEmailFiles WHERE BatchRef = @batchRef ORDER BY ID DESC", new { batchRef }, Ct)));
    }

    /// <summary>Uploads an attachment for a batch. Files are saved under App:UploadsPath (default: uploads in the app folder).</summary>
    [HttpPost("batches/{batchRef}/attachments")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(100_000_000)]
    public async Task<IActionResult> AddAttachment(string batchRef, [FromForm] BulkMailAttachmentRequest req)
    {
        var folder = UploadsFolder();
        Directory.CreateDirectory(folder);
        var fileName = Path.GetFileName(req.File.FileName);
        var path = Path.Combine(folder, $"{DateTime.Now:yyyyMMddHHmmssfff}_{fileName}");
        await using (var fs = System.IO.File.Create(path))
            await req.File.CopyToAsync(fs, Ct);

        await using var cn = await db.OpenEagmAsync(Ct);
        await cn.ExecuteAsync(Cmd("INSERT INTO BulkEmailFiles (BatchRef, Attach_str, DocumentName) VALUES (@batchRef, @path, @fileName)",
            new { batchRef, path, fileName }, Ct));
        return Done("Attachment uploaded");
    }

    /// <summary>Downloads an attachment.</summary>
    [HttpGet("attachments/{id}")]
    public async Task<IActionResult> DownloadAttachment(long id)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var file = await cn.QueryFirstOrDefaultAsync<(string? Path, string? Name)>(Cmd(
            "SELECT Attach_str, DocumentName FROM BulkEmailFiles WHERE ID = @id", new { id }, Ct));
        if (string.IsNullOrWhiteSpace(file.Path) || !System.IO.File.Exists(file.Path)) return Fail("Attachment not found.", 404);
        return PhysicalFile(Path.GetFullPath(file.Path), "application/octet-stream", file.Name ?? Path.GetFileName(file.Path));
    }

    /// <summary>
    /// Queues a message for every recipient, either from a company's register or from an uploaded Excel file
    /// (multipart/form-data). A subject that is still awaiting approval cannot be reused.
    /// </summary>
    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(100_000_000)]
    public async Task<IActionResult> Send([FromForm] BulkMailRequest req)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var pending = await cn.ExecuteScalarAsync<int>(Cmd(
            "SELECT COUNT(1) FROM BulkEmaill WHERE subject = @Subject AND proccessed IS NULL", new { req.Subject }, Ct));
        if (pending > 0) return Fail("Message with the same subject already exist but are not yet approved", 409);

        int queued;
        if (req.File is not null)
        {
            if (!ExcelReader.IsExcel(req.File)) return Fail("File Type Invalid");
            var table = ExcelReader.ReadFirstSheet(req.File, firstRowIsHeader: false);
            var rows = table.Rows.Cast<DataRow>().Skip(1)
                .Select(r => new { shareholder = ExcelReader.Cell(r, 0), email = ExcelReader.Cell(r, 1) })
                .Where(r => r.email != "")
                .Select(r => new { r.shareholder, r.email, req.Body, req.Subject, by = CurrentUsername, req.BatchRef })
                .ToList();
            queued = await cn.ExecuteAsync(Cmd("""
                INSERT INTO BulkEmaill (shareholder, email_Address, date_Created, body, [subject], [CreatedBy], [BatchRef], proccessed)
                VALUES (@shareholder, @email, GETDATE(), @Body, @Subject, @by, @BatchRef, '1')
                """, rows, Ct, timeout: LongTimeout));
        }
        else
        {
            if (string.IsNullOrWhiteSpace(req.Company)) return Fail("Select a company or upload a recipients file");
            queued = await cn.ExecuteAsync(Cmd("""
                INSERT INTO BulkEmaill (shareholder, email_address, date_Created, proccessed, body, [subject], [CreatedBy], [BatchRef])
                SELECT SHAREHOLDER, email, GETDATE(), '1', @Body, @Subject, @by, @BatchRef FROM master
                WHERE Company = @Company AND SHARES <> 0 AND email IS NOT NULL AND email LIKE '%_@__%.__%'
                """, new { req.Body, req.Subject, by = CurrentUsername, req.BatchRef, req.Company }, Ct, timeout: LongTimeout));
        }
        return Ok(new { message = "emails sent, awaiting approval", queued });
    }

    // ---------- approval (Kshares BulkEmaill) ----------

    /// <summary>Subjects awaiting approval.</summary>
    [HttpGet("pending")]
    public async Task<IActionResult> Pending()
    {
        await using var ks = await db.OpenKsharesAsync(Ct);
        return Ok(await ks.QueryAsync<string>(Cmd(
            "SELECT DISTINCT [subject] FROM dbo.BulkEmaill WHERE proccessed IS NULL ORDER BY [subject]", ct: Ct)));
    }

    /// <summary>Body, author, batch and attachments of a pending message.</summary>
    [HttpGet("pending/message")]
    public async Task<IActionResult> PendingMessage([FromQuery, Required] string subject)
    {
        await using var ks = await db.OpenKsharesAsync(Ct);
        var msg = await ks.QueryFirstOrDefaultAsync(Cmd(
            "SELECT TOP 1 body, CreatedBy, BatchRef FROM dbo.BulkEmaill WHERE proccessed IS NULL AND subject = @subject", new { subject }, Ct));
        if (msg is null) return Fail("Message not found.", 404);
        var attachments = await ks.QueryAsync(Cmd(
            "SELECT ID, BatchRef, DocumentName FROM dbo.BulkEmailFiles WHERE BatchRef = @batchRef ORDER BY ID DESC",
            new { batchRef = (string?)msg.BatchRef }, Ct));
        return Ok(new { subject, body = (string?)msg.body, createdBy = (string?)msg.CreatedBy, batchRef = (string?)msg.BatchRef, attachments });
    }

    [HttpPost("pending/approve")]
    public Task<IActionResult> Approve(BulkMailDecision req) => Decide(req.Subject, 1, "emails approved");

    [HttpPost("pending/reject")]
    public Task<IActionResult> Reject(BulkMailDecision req) => Decide(req.Subject, 4, "emails rejected");

    private async Task<IActionResult> Decide(string subject, int status, string message)
    {
        await using var ks = await db.OpenKsharesAsync(Ct);
        var createdBy = await ks.QueryFirstOrDefaultAsync<string?>(Cmd(
            "SELECT TOP 1 CreatedBy FROM dbo.BulkEmaill WHERE subject = @subject AND proccessed IS NULL", new { subject }, Ct));
        if (createdBy is null) return Fail("Message not found.", 404);
        if (string.Equals(createdBy, CurrentUsername, StringComparison.OrdinalIgnoreCase)) return Fail("Cannot approve/reject own creation", 403);

        await ks.ExecuteAsync(Cmd("""
            UPDATE dbo.BulkEmaill SET proccessed = @status, [ApprovedBy] = @by, [ApprovedDateTime] = GETDATE()
            WHERE [subject] = @subject AND proccessed IS NULL
            """, new { status, by = CurrentUsername, subject }, Ct));
        return Done(message);
    }

    private string UploadsFolder()
    {
        var configured = config["App:UploadsPath"];
        return string.IsNullOrWhiteSpace(configured) ? Path.Combine(env.ContentRootPath, "uploads") : configured;
    }
}
