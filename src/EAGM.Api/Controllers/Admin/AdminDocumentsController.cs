using System.ComponentModel.DataAnnotations;
using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers.Admin;

public sealed class DocumentUploadRequest
{
    [Required] public string Description { get; set; } = "";
    /// <summary>all_agms.company the document belongs to (attendees see documents of the active meeting's company).</summary>
    [Required] public string Company { get; set; } = "";
    [Required] public IFormFile File { get; set; } = null!;
}

/// <summary>Replaces Admin/DocumentUploads.aspx and viewDocument.aspx (meeting documents stored in Micro_DOCUMENTS).</summary>
[Route("api/admin/documents")]
[Authorize(Policy = Policies.Admin)]
public sealed class AdminDocumentsController(IDbConnectionFactory db) : ApiControllerBase
{
    // Same extensions and content types the old page accepted.
    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpg",
        [".jpeg"] = "image/jpg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".doc"] = "application/msword",
        [".docx"] = "application/msword",
        [".xls"] = "application/x-msexcel",
        [".xlsx"] = "application/x-msexcel",
        [".pdf"] = "application/pdf",
    };

    /// <summary>All uploaded documents (without the file content).</summary>
    [HttpGet]
    public async Task<IActionResult> List()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd(
            "SELECT ID, Company, DOC_DESC, DOC_FILENAME, DOC_TYPE, DOC_EXT, CreatedBy FROM Micro_DOCUMENTS ORDER BY ID DESC", ct: Ct)));
    }

    /// <summary>Companies that have meetings (for the upload's company field).</summary>
    [HttpGet("companies")]
    public async Task<IActionResult> Companies()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync<string>(Cmd("SELECT DISTINCT company FROM all_agms ORDER BY company", ct: Ct)));
    }

    /// <summary>Downloads a document.</summary>
    [HttpGet("{id}")]
    public async Task<IActionResult> Download(long id)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var doc = await cn.QueryFirstOrDefaultAsync<StoredDocument>(Cmd(
            "SELECT DOC_DATA AS Data, DOC_TYPE AS Type, DOC_FILENAME AS Name FROM Micro_DOCUMENTS WHERE ID = @id", new { id }, Ct));
        return doc is null ? Fail("Document not found.", 404) : File(doc.Data, doc.Type ?? "application/octet-stream", doc.Name);
    }

    private sealed class StoredDocument
    {
        public byte[] Data { get; set; } = [];
        public string? Type { get; set; }
        public string? Name { get; set; }
    }

    /// <summary>Uploads a document (multipart/form-data). Allowed: jpg, jpeg, png, gif, doc, docx, xls, xlsx, pdf.</summary>
    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(100_000_000)]
    public async Task<IActionResult> Upload([FromForm] DocumentUploadRequest req)
    {
        var fileName = Path.GetFileName(req.File.FileName);
        var ext = Path.GetExtension(fileName);
        if (!ContentTypes.TryGetValue(ext, out var contentType)) return Fail("Select correct file type");

        using var ms = new MemoryStream();
        await req.File.CopyToAsync(ms, Ct);

        await using var cn = await db.OpenEagmAsync(Ct);
        var id = await cn.QuerySingleAsync<long>(Cmd("""
            INSERT INTO Micro_DOCUMENTS (CreatedBy, DOC_DATA, DOC_FILENAME, DOC_TYPE, DOC_DESC, DOC_EXT, Company)
            VALUES (@by, @data, @fileName, @contentType, @description, @ext, @company);
            SELECT CONVERT(bigint, SCOPE_IDENTITY());
            """, new { by = CurrentUsername, data = ms.ToArray(), fileName, contentType, description = req.Description, ext, company = req.Company }, Ct));
        return Ok(new { message = "File Saved", id });
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(long id)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var n = await cn.ExecuteAsync(Cmd("DELETE FROM Micro_DOCUMENTS WHERE ID = @id", new { id }, Ct));
        return n == 0 ? Fail("Error deleting file", 404) : Done("File Deleted successfully");
    }
}
