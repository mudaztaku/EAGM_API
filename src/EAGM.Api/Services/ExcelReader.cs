using System.Data;
using ExcelDataReader;

namespace EAGM.Api.Services;

/// <summary>
/// Reads the first worksheet of an uploaded .xls/.xlsx file. Replaces the old Jet/ACE OLEDB code,
/// which needed the Office drivers installed on the server.
/// </summary>
public static class ExcelReader
{
    public static readonly string[] AllowedExtensions = [".xls", ".xlsx"];

    public static bool IsExcel(IFormFile file) =>
        AllowedExtensions.Contains(Path.GetExtension(file.FileName), StringComparer.OrdinalIgnoreCase);

    /// <param name="firstRowIsHeader">
    /// true = first row holds column names (old code's HDR=Yes), false = every row is data (HDR=No).
    /// </param>
    public static DataTable ReadFirstSheet(IFormFile file, bool firstRowIsHeader)
    {
        using var stream = file.OpenReadStream();
        using var reader = ExcelReaderFactory.CreateReader(stream);
        var ds = reader.AsDataSet(new ExcelDataSetConfiguration
        {
            ConfigureDataTable = _ => new ExcelDataTableConfiguration { UseHeaderRow = firstRowIsHeader },
        });
        return ds.Tables.Count > 0 ? ds.Tables[0] : new DataTable();
    }

    public static string Cell(DataRow row, int index) =>
        index < row.Table.Columns.Count ? Convert.ToString(row[index])?.Trim() ?? "" : "";
}
