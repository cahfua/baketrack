using BakeTrack.Models;
using BakeTrack.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BakeTrack.Endpoints;

/// <summary>
/// Provides Admin-only downloadable CSV reports.
/// </summary>
public static class ReportEndpoints
{
    private const string CsvContentType =
        "text/csv; charset=utf-8";

    public static IEndpointRouteBuilder MapReportEndpoints(
        this IEndpointRouteBuilder app)
    {
        var reports = app.MapGroup("/api/reports")
            .RequireAuthorization(policy =>
                policy.RequireRole(AppRoles.Admin));

        reports.MapGet("/inventory", ExportInventoryAsync);
        reports.MapGet("/production", ExportProductionAsync);
        reports.MapGet("/consumption", ExportConsumptionAsync);
        reports.MapGet("/waste", ExportWasteAsync);
        reports.MapGet("/expiry", ExportExpiryAsync);

        return app;
    }

    private static async Task<IResult> ExportInventoryAsync(
        ReportService reportService,
        CsvExportService csvService,
        CancellationToken cancellationToken)
    {
        var rows = await reportService.GetInventoryReportAsync(
            cancellationToken);

        var csv = csvService.ExportInventory(rows);

        var filename =
            $"inventory-report-{DateTime.UtcNow:yyyy-MM-dd}.csv";

        return Results.File(
            csv,
            CsvContentType,
            filename);
    }

    private static async Task<IResult> ExportProductionAsync(
        DateOnly fromDate,
        DateOnly toDate,
        ReportService reportService,
        CsvExportService csvService,
        CancellationToken cancellationToken)
    {
        if (!ReportService.IsValidDateRange(fromDate, toDate))
        {
            return Results.BadRequest(
                "The report date range is invalid.");
        }

        var report = await reportService.GetReportAsync(
            fromDate,
            toDate,
            cancellationToken);

        var csv = csvService.ExportProduction(
            report.Production);

        return Results.File(
            csv,
            CsvContentType,
            GetFilename("production", fromDate, toDate));
    }

    private static async Task<IResult> ExportConsumptionAsync(
        DateOnly fromDate,
        DateOnly toDate,
        ReportService reportService,
        CsvExportService csvService,
        CancellationToken cancellationToken)
    {
        if (!ReportService.IsValidDateRange(fromDate, toDate))
        {
            return Results.BadRequest(
                "The report date range is invalid.");
        }

        var report = await reportService.GetReportAsync(
            fromDate,
            toDate,
            cancellationToken);

        var csv = csvService.ExportConsumption(
            report.Consumption);

        return Results.File(
            csv,
            CsvContentType,
            GetFilename("consumption", fromDate, toDate));
    }

    private static async Task<IResult> ExportWasteAsync(
        DateOnly fromDate,
        DateOnly toDate,
        ReportService reportService,
        CsvExportService csvService,
        CancellationToken cancellationToken)
    {
        if (!ReportService.IsValidDateRange(fromDate, toDate))
        {
            return Results.BadRequest(
                "The report date range is invalid.");
        }

        var report = await reportService.GetReportAsync(
            fromDate,
            toDate,
            cancellationToken);

        var csv = csvService.ExportWaste(report.Waste);

        return Results.File(
            csv,
            CsvContentType,
            GetFilename("waste", fromDate, toDate));
    }

    private static async Task<IResult> ExportExpiryAsync(
        ReportService reportService,
        CsvExportService csvService,
        CancellationToken cancellationToken)
    {
        var rows = await reportService.GetExpiryReportAsync(
            cancellationToken);

        var csv = csvService.ExportInventory(rows);

        var filename =
            $"expiry-report-{DateTime.UtcNow:yyyy-MM-dd}.csv";

        return Results.File(
            csv,
            CsvContentType,
            filename);
    }

    private static string GetFilename(
        string reportType,
        DateOnly fromDate,
        DateOnly toDate)
    {
        return $"{reportType}-report-" +
               $"{fromDate:yyyy-MM-dd}-to-" +
               $"{toDate:yyyy-MM-dd}.csv";
    }
}