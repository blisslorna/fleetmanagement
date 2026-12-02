using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.BankIntegration.Parsers;

namespace FleetLedger.Tests;

public class BankStatementParserTests
{
    private readonly ProfileDrivenCsvParser _csvParser = new();

    [Fact]
    public async Task ProfileDrivenParser_ParsesEquityCsv_ExtractsDepositsAndIgnoresDebits()
    {
        // Arrange
        var csvContent =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "22/09/2026,EQ1001,MOBILE MONEY TRANSFER FROM 254712345678 JOHN KAMAU,,3000.00\n" +
            "22/09/2026,EQ1002,CHG: SMS NOTIFICATION FEE,15.00,\n" +
            "22/09/2026,EQ1003,MPESA DEPOSIT PETER MWANGI,,2500.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csvContent));

        // Act
        var result = await _csvParser.ParseAsync(stream, "equity_sept2026.csv", PredefinedBankProfiles.Equity);

        // Assert
        Assert.Equal(3, result.ValidRows.Count + result.PartialRows.Count);
        Assert.Empty(result.ParseErrors);

        var deposit1 = result.ValidRows[0];
        Assert.Equal("EQ1001", deposit1.ExternalReference);
        Assert.Equal(3000.00m, deposit1.Amount);
        Assert.Equal(TransactionDirection.Credit, deposit1.Direction);
        Assert.Equal(BankTransactionType.Deposit, deposit1.TransactionType);
        Assert.Contains("JOHN KAMAU", deposit1.DepositorName.ToUpperInvariant());

        var feeRow = result.ValidRows[1];
        Assert.Equal("EQ1002", feeRow.ExternalReference);
        Assert.Equal(15.00m, feeRow.Amount);
        Assert.Equal(TransactionDirection.Debit, feeRow.Direction);
        Assert.Equal(BankTransactionType.BankCharge, feeRow.TransactionType);

        var deposit2 = result.ValidRows[2];
        Assert.Equal(2500.00m, deposit2.Amount);
        Assert.Equal(TransactionDirection.Credit, deposit2.Direction);
    }

    [Fact]
    public async Task ProfileDrivenParser_ParsesCoopCsv_ExtractsTransactions()
    {
        // Arrange
        var csvContent =
            "Post Date,Document Number,Narrative,Debit Amount,Credit Amount\n" +
            "22/09/2026,COOP771,TRANSFER FROM 011092837482 DAVID OTIENO,,5000.00\n" +
            "22/09/2026,COOP772,MONTHLY LEDGER MAINTENANCE FEE,250.00,\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csvContent));

        // Act
        var result = await _csvParser.ParseAsync(stream, "coop_stmt.csv", PredefinedBankProfiles.Coop);

        // Assert
        Assert.Equal(2, result.ValidRows.Count);
        var credit = result.ValidRows[0];
        Assert.Equal(5000.00m, credit.Amount);
        Assert.Equal(TransactionDirection.Credit, credit.Direction);
        Assert.Contains("DAVID OTIENO", credit.DepositorName.ToUpperInvariant());

        var debit = result.ValidRows[1];
        Assert.Equal(250.00m, debit.Amount);
        Assert.Equal(TransactionDirection.Debit, debit.Direction);
        Assert.Equal(BankTransactionType.BankCharge, debit.TransactionType);
    }

    [Fact]
    public async Task ProfileDrivenParser_ParsesKcbCsv_ExtractsTransactions()
    {
        // Arrange
        var csvContent =
            "Booking Date,Reference Number,Narrative,Debit,Credit\n" +
            "22-09-2026,KCB9901,DEPOSIT BY JOHN KAMAU,,3500.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csvContent));

        // Act
        var result = await _csvParser.ParseAsync(stream, "kcb_stmt.csv", PredefinedBankProfiles.Kcb);

        // Assert
        Assert.Single(result.ValidRows);
        var row = result.ValidRows[0];
        Assert.Equal("KCB9901", row.ExternalReference);
        Assert.Equal(3500.00m, row.Amount);
        Assert.Equal(TransactionDirection.Credit, row.Direction);
        Assert.Contains("JOHN KAMAU", row.DepositorName.ToUpperInvariant());
    }

    [Fact]
    public async Task ProfileDrivenParser_ParsesStanbicAndNcbaCsv_ExtractsTransactions()
    {
        // Arrange
        var csvContent =
            "Value Date,Customer Reference,Description,Amount\n" +
            "2026-09-22,STB551,IFT/JOHN KAMAU/REMITTANCE,4000.00\n" +
            "2026-09-22,STB552,EXCISE DUTY CHARGE,-40.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csvContent));

        // Act
        var result = await _csvParser.ParseAsync(stream, "stanbic.csv", PredefinedBankProfiles.Stanbic);

        // Assert
        Assert.Equal(2, result.ValidRows.Count);
        var row1 = result.ValidRows[0];
        Assert.Equal(4000.00m, row1.Amount);
        Assert.Equal(TransactionDirection.Credit, row1.Direction);

        var row2 = result.ValidRows[1];
        Assert.Equal(40.00m, row2.Amount);
        Assert.Equal(TransactionDirection.Debit, row2.Direction);
        Assert.Equal(BankTransactionType.BankCharge, row2.TransactionType);
    }

}
