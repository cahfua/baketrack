using System.Globalization;
using System.Text;

namespace BakeTrack.Services;

/// <summary>
/// Converts bakery reporting data into downloadable CSV files.
/// </summary>
public class CsvExportService
{
    public byte[] ExportProduction(
        IEnumerable<ProductionReportRow> rows)
    {
        var csv = new StringBuilder();

        AppendRow(csv,
            "Product",
            "Category",
            "Units Produced",
            "Production Events");

        foreach (var row in rows)
        {
            AppendRow(csv,
                row.ProductName,
                row.Category,
                FormatNumber(row.UnitsProduced),
                FormatNumber(row.ProductionEvents));
        }

        return EncodeCsv(csv);
    }

    public byte[] ExportConsumption(
        IEnumerable<IngredientMovementReportRow> rows)
    {
        return ExportMovements(rows, "Quantity Consumed");
    }

    public byte[] ExportWaste(
        IEnumerable<IngredientMovementReportRow> rows)
    {
        return ExportMovements(rows, "Quantity Wasted");
    }

    public byte[] ExportInventory(
        IEnumerable<InventoryReportRow> rows)
    {
        var csv = new StringBuilder();

        AppendRow(csv,
            "Ingredient",
            "Unit",
            "Quantity In Stock",
            "Minimum Stock Level",
            "Expiry Date",
            "Stock Status",
            "Expiry Status");

        foreach (var row in rows)
        {
            AppendRow(csv,
                row.IngredientName,
                row.Unit,
                FormatNumber(row.QuantityInStock),
                FormatNumber(row.LowStockThreshold),
                row.ExpiryDate?.ToString(
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture) ?? string.Empty,
                row.IsLowStock ? "Low Stock" : "In Stock",
                row.ExpiryStatus);
        }

        return EncodeCsv(csv);
    }

    private static byte[] ExportMovements(
        IEnumerable<IngredientMovementReportRow> rows,
        string quantityHeader)
    {
        var csv = new StringBuilder();

        AppendRow(csv,
            "Ingredient",
            "Unit",
            quantityHeader,
            "Transaction Count");

        foreach (var row in rows)
        {
            AppendRow(csv,
                row.IngredientName,
                row.Unit,
                FormatNumber(row.TotalQuantity),
                FormatNumber(row.TransactionCount));
        }

        return EncodeCsv(csv);
    }

    private static void AppendRow(
        StringBuilder csv,
        params string[] values)
    {
        csv.Append(string.Join(
            ",",
            values.Select(EscapeField)));

        csv.Append("\r\n");
    }

    /// <summary>
    /// Escapes CSV special characters and protects against
    /// spreadsheet formula injection.
    /// </summary>
    private static string EscapeField(string value)
    {
        value ??= string.Empty;

        var trimmed = value.TrimStart();

        if ((trimmed.Length > 0 &&
             trimmed[0] is '=' or '+' or '-' or '@') ||
            value.StartsWith('\t') ||
            value.StartsWith('\r') ||
            value.StartsWith('\n'))
        {
            value = "'" + value;
        }

        if (value.Contains(',') ||
            value.Contains('"') ||
            value.Contains('\r') ||
            value.Contains('\n'))
        {
            return "\"" +
                   value.Replace("\"", "\"\"") +
                   "\"";
        }

        return value;
    }

    private static string FormatNumber(decimal value)
    {
        return value.ToString(
            "0.###",
            CultureInfo.InvariantCulture);
    }

    private static string FormatNumber(long value)
    {
        return value.ToString(
            CultureInfo.InvariantCulture);
    }

    private static byte[] EncodeCsv(StringBuilder csv)
    {
        // Include a UTF-8 BOM for Microsoft Excel compatibility.
        var encoding = new UTF8Encoding(
            encoderShouldEmitUTF8Identifier: true);

        return encoding.GetPreamble()
            .Concat(encoding.GetBytes(csv.ToString()))
            .ToArray();
    }
}