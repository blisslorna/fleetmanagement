using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ClosedXML.Excel;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class ReportExportTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public async Task ExportExcelGeneratesValidXlsxWorkbookWithCorrectCalculatedValues()
    {
        using var db = CreateInMemoryDbContext("export_excel_valid");
        var reportService = new ReportService(db);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDA 999A", Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);

        var remittance = new DailyRemittance { Id = 1, VehicleId = 1, RemittanceDate = new DateTime(2026, 9, 15), ExpectedAmount = 5000m, Status = DailyRemittanceStatus.FullyPaid };
        db.DailyRemittances.Add(remittance);

        var payment = new Payment { Id = 1, VehicleId = 1, Amount = 5000m, PaymentDate = new DateTime(2026, 9, 15), Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);

        db.PaymentAllocations.Add(new PaymentAllocation { Id = 1, DailyRemittanceId = 1, PaymentId = 1, AllocatedAmount = 5000m, Status = PaymentAllocationStatus.Active });
        db.Expenses.Add(new Expense { Id = 1, VehicleId = 1, ExpenseScope = ExpenseScope.Vehicle, Amount = 1500m, ExpenseDate = new DateTime(2026, 9, 15), Status = ExpenseStatus.Active });

        await db.SaveChangesAsync();

        var request = new ExportRequestDto(
            ReportType: ReportType.FleetProfitLoss,
            DateRange: new DateRangeFilterDto(new DateTime(2026, 9, 1), new DateTime(2026, 9, 30)),
            Format: ReportExportFormat.Excel
        );

        var result = await reportService.ExportReportAsync(request);

        Assert.NotNull(result);
        Assert.True(File.Exists(result.FilePath));
        Assert.EndsWith(".xlsx", result.FileName);

        // Open generated workbook using ClosedXML to inspect cells
        using var workbook = new XLWorkbook(result.FilePath);
        var worksheet = workbook.Worksheet("Fleet P&L");
        Assert.NotNull(worksheet);

        // Row 5 is our vehicle data row: Col 1 = Reg, Col 4 = Allocated, Col 8 = Expenses, Col 9 = Net Result
        Assert.Equal("KDA 999A", worksheet.Cell(5, 1).GetString());
        Assert.Equal(5000m, worksheet.Cell(5, 4).GetValue<decimal>());
        Assert.Equal(1500m, worksheet.Cell(5, 8).GetValue<decimal>());
        Assert.Equal(3500m, worksheet.Cell(5, 9).GetValue<decimal>());

        // Total Fleet Summary row (Row 6)
        Assert.Equal("TOTAL FLEET SUMMARY", worksheet.Cell(6, 1).GetString());
        Assert.Equal(5000m, worksheet.Cell(6, 4).GetValue<decimal>());
        Assert.Equal(1500m, worksheet.Cell(6, 8).GetValue<decimal>());
        Assert.Equal(3500m, worksheet.Cell(6, 9).GetValue<decimal>());

        // Clean up test file
        try { File.Delete(result.FilePath); } catch { }
    }

    [Fact]
    public async Task ExportCsvProducesRfc4180FormattedStreamWithHeaderAndRawDecimals()
    {
        using var db = CreateInMemoryDbContext("export_csv_valid");
        var reportService = new ReportService(db);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDA 888B", Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);

        var remittance = new DailyRemittance { Id = 1, VehicleId = 1, RemittanceDate = new DateTime(2026, 9, 10), ExpectedAmount = 4000m, Status = DailyRemittanceStatus.FullyPaid };
        db.DailyRemittances.Add(remittance);

        var payment = new Payment { Id = 1, VehicleId = 1, Amount = 4000m, PaymentDate = new DateTime(2026, 9, 10), Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);

        db.PaymentAllocations.Add(new PaymentAllocation { Id = 1, DailyRemittanceId = 1, PaymentId = 1, AllocatedAmount = 4000m, Status = PaymentAllocationStatus.Active });

        await db.SaveChangesAsync();

        var request = new ExportRequestDto(
            ReportType: ReportType.FleetProfitLoss,
            DateRange: new DateRangeFilterDto(new DateTime(2026, 9, 1), new DateTime(2026, 9, 30)),
            Format: ReportExportFormat.Csv
        );

        var result = await reportService.ExportReportAsync(request);

        Assert.NotNull(result);
        Assert.True(File.Exists(result.FilePath));
        Assert.EndsWith(".csv", result.FileName);

        var content = await File.ReadAllTextAsync(result.FilePath);
        Assert.Contains("RegistrationNumber,Route,Driver,AllocatedRemittances", content);
        Assert.Contains("KDA 888B", content);
        Assert.Contains("4000.00", content); // Raw numeric decimals, no KES currency symbol

        try { File.Delete(result.FilePath); } catch { }
    }

    [Fact]
    public async Task ExportHtmlProducesPrintableDocument()
    {
        using var db = CreateInMemoryDbContext("export_html_valid");
        var reportService = new ReportService(db);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDA 777C", Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var request = new ExportRequestDto(
            ReportType: ReportType.FleetProfitLoss,
            DateRange: new DateRangeFilterDto(new DateTime(2026, 9, 1), new DateTime(2026, 9, 30)),
            Format: ReportExportFormat.HtmlPrintable
        );

        var result = await reportService.ExportReportAsync(request);

        Assert.NotNull(result);
        Assert.True(File.Exists(result.FilePath));
        Assert.EndsWith(".html", result.FileName);

        var html = await File.ReadAllTextAsync(result.FilePath);
        Assert.Contains("<!DOCTYPE html>", html);
        Assert.Contains("FleetLedger — Fleet Profit & Loss Statement", html);
        Assert.Contains("window.print()", html);

        try { File.Delete(result.FilePath); } catch { }
    }
}
