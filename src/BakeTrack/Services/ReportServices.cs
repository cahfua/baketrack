using BakeTrack.Data;
using BakeTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace BakeTrack.Services;

public sealed record ProductionReportRow(
    int ProductId,
    string ProductName,
    string Category,
    long UnitsProduced,
    long ProductionEvents);

public sealed record IngredientMovementReportRow(
    int IngredientId,
    string IngredientName,
    string Unit,
    decimal TotalQuantity,
    long TransactionCount);

public sealed record InventoryReportRow(
    int IngredientId,
    string IngredientName,
    string Unit,
    decimal QuantityInStock,
    decimal LowStockThreshold,
    DateOnly? ExpiryDate,
    bool IsLowStock,
    string ExpiryStatus);

public sealed record BakeryReportSummary(
    long TotalUnitsProduced,
    long ProductionEvents,
    long ConsumptionEvents,
    long WasteEvents);

public sealed record BakeryReport(
    DateOnly FromDate,
    DateOnly ToDate,
    BakeryReportSummary Summary,
    IReadOnlyList<ProductionReportRow> Production,
    IReadOnlyList<IngredientMovementReportRow> Consumption,
    IReadOnlyList<IngredientMovementReportRow> Waste);

/// <summary>
/// Provides production, ingredient consumption, waste,
/// and current inventory reports.
/// All report date calculations use UTC.
/// </summary>
public class ReportService
{
    private readonly IDbContextFactory<BakeryDbContext> _dbFactory;

    public ReportService(
        IDbContextFactory<BakeryDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    public static bool IsValidDateRange(
        DateOnly fromDate,
        DateOnly toDate)
    {
        return fromDate <= toDate &&
               toDate < DateOnly.MaxValue;
    }

    /// <summary>
    /// Returns production, consumption, and waste reports
    /// for an inclusive UTC date range.
    /// </summary>
    public async Task<BakeryReport> GetReportAsync(
        DateOnly fromDate,
        DateOnly toDate,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidDateRange(fromDate, toDate))
        {
            throw new ArgumentException(
                "The report date range is invalid.");
        }

        var fromUtc = fromDate.ToDateTime(
            TimeOnly.MinValue,
            DateTimeKind.Utc);

        var toExclusiveUtc = toDate.AddDays(1).ToDateTime(
            TimeOnly.MinValue,
            DateTimeKind.Utc);

        await using var db =
            await _dbFactory.CreateDbContextAsync(
                cancellationToken);

        // Production totals grouped by product.
        var productionData = await db.ProductionRecords
            .AsNoTracking()
            .Where(p =>
                p.ProductionDate >= fromUtc &&
                p.ProductionDate < toExclusiveUtc)
            .GroupBy(p => new
            {
                p.ProductId,
                ProductName = p.Product.Name,
                p.Product.Category
            })
            .Select(g => new
            {
                ProductId = g.Key.ProductId,
                ProductName = g.Key.ProductName,
                Category = g.Key.Category,
                UnitsProduced = g.Sum(p => (long)p.QuantityProduced),
                ProductionEvents = g.LongCount()
            })
            .OrderBy(p => p.ProductName)
            .ToListAsync(cancellationToken);

        var production = productionData
            .Select(p => new ProductionReportRow(
                p.ProductId,
                p.ProductName,
                p.Category,
                p.UnitsProduced,
                p.ProductionEvents))
            .ToList();

        // Ingredient consumption from production deductions.
        var consumption = await GetMovementReportAsync(
            db,
            TransactionReasons.Production,
            fromUtc,
            toExclusiveUtc,
            cancellationToken);

        // Ingredient waste from recorded waste deductions.
        var waste = await GetMovementReportAsync(
            db,
            TransactionReasons.Waste,
            fromUtc,
            toExclusiveUtc,
            cancellationToken);

        var summary = new BakeryReportSummary(
            production.Sum(p => p.UnitsProduced),
            production.Sum(p => p.ProductionEvents),
            consumption.Sum(c => c.TransactionCount),
            waste.Sum(w => w.TransactionCount));

        return new BakeryReport(
            fromDate,
            toDate,
            summary,
            production,
            consumption,
            waste);
    }

    /// <summary>
    /// Retrieves ingredient consumption or waste totals
    /// grouped by ingredient and measurement unit.
    /// </summary>
    private static async Task<List<IngredientMovementReportRow>>
        GetMovementReportAsync(
            BakeryDbContext db,
            string reason,
            DateTime fromUtc,
            DateTime toExclusiveUtc,
            CancellationToken cancellationToken)
    {
        var movementData = await db.InventoryTransactions
            .AsNoTracking()
            .Where(t =>
                t.Reason == reason &&
                t.QuantityChange < 0 &&
                t.Date >= fromUtc &&
                t.Date < toExclusiveUtc)
            .GroupBy(t => new
            {
                t.IngredientId,
                IngredientName = t.Ingredient.Name,
                t.Ingredient.Unit
            })
            .Select(g => new
            {
                IngredientId = g.Key.IngredientId,
                IngredientName = g.Key.IngredientName,
                Unit = g.Key.Unit,
                TotalQuantity = -g.Sum(t => t.QuantityChange),
                TransactionCount = g.LongCount()
            })
            .OrderBy(t => t.IngredientName)
            .ToListAsync(cancellationToken);

        return movementData
            .Select(t => new IngredientMovementReportRow(
                t.IngredientId,
                t.IngredientName,
                t.Unit,
                t.TotalQuantity,
                t.TransactionCount))
            .ToList();
    }

    /// <summary>
    /// Retrieves a current inventory snapshot, including
    /// low-stock and expiry statuses.
    /// </summary>
    public async Task<List<InventoryReportRow>>
        GetInventoryReportAsync(
            CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        await using var db =
            await _dbFactory.CreateDbContextAsync(
                cancellationToken);

        var ingredients = await db.Ingredients
            .AsNoTracking()
            .OrderBy(i => i.Name)
            .ToListAsync(cancellationToken);

        return ingredients
            .Select(i => new InventoryReportRow(
                i.Id,
                i.Name,
                i.Unit,
                i.QuantityInStock,
                i.LowStockThreshold,
                i.ExpiryDate,
                i.QuantityInStock <= i.LowStockThreshold,
                GetExpiryStatus(i.ExpiryDate, today)))
            .ToList();
    }

    /// <summary>
    /// Retrieves ingredients that are expired or
    /// approaching their expiry date.
    /// </summary>
    public async Task<List<InventoryReportRow>>
        GetExpiryReportAsync(
            CancellationToken cancellationToken = default)
    {
        var inventory = await GetInventoryReportAsync(
            cancellationToken);

        return inventory
            .Where(i =>
                i.ExpiryStatus == "Expired" ||
                i.ExpiryStatus == "Expiring Soon")
            .OrderBy(i => i.ExpiryDate)
            .ThenBy(i => i.IngredientName)
            .ToList();
    }

    /// <summary>
    /// Uses the same UTC expiry window as the Dashboard.
    /// </summary>
    public static string GetExpiryStatus(
        DateOnly? expiryDate,
        DateOnly today)
    {
        if (!expiryDate.HasValue)
        {
            return "No Expiry Date";
        }

        if (expiryDate.Value < today)
        {
            return "Expired";
        }

        var cutoff = today.AddDays(
            DashboardService.ExpiringSoonDays);

        if (expiryDate.Value <= cutoff)
        {
            return "Expiring Soon";
        }

        return "Not Expiring Soon";
    }
}