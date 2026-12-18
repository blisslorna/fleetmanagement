using Microsoft.EntityFrameworkCore;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Infrastructure.Data;

public class FleetLedgerDbContext(DbContextOptions<FleetLedgerDbContext> options) : DbContext(options)
{

    public DbSet<Owner> Owners => Set<Owner>();
    public DbSet<BankImportBatch> BankImportBatches => Set<BankImportBatch>();
    public DbSet<BankTransaction> BankTransactions => Set<BankTransaction>();
    public DbSet<WebhookAuditLog> WebhookAuditLogs => Set<WebhookAuditLog>();
    public DbSet<Route> Routes => Set<Route>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<Driver> Drivers => Set<Driver>();
    public DbSet<DriverRouteAssignment> DriverRouteAssignments => Set<DriverRouteAssignment>();
    public DbSet<DriverIncident> DriverIncidents => Set<DriverIncident>();
    public DbSet<VehicleMileageLog> VehicleMileageLogs => Set<VehicleMileageLog>();
    public DbSet<DriverPaymentName> DriverPaymentNames => Set<DriverPaymentName>();
    public DbSet<DriverVehicleAssignment> DriverVehicleAssignments => Set<DriverVehicleAssignment>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentMatchReview> PaymentMatchReviews => Set<PaymentMatchReview>();
    public DbSet<DailyRemittance> DailyRemittances => Set<DailyRemittance>();
    public DbSet<DailyRemittanceAdjustment> DailyRemittanceAdjustments => Set<DailyRemittanceAdjustment>();
    public DbSet<DailyRemittanceDriverShift> DailyRemittanceDriverShifts => Set<DailyRemittanceDriverShift>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<MaintenanceRecord> MaintenanceRecords => Set<MaintenanceRecord>();
    public DbSet<VehicleDocument> VehicleDocuments => Set<VehicleDocument>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<DriverComplianceRecord> DriverComplianceRecords => Set<DriverComplianceRecord>();
    public DbSet<FinancialReversalRecord> FinancialReversalRecords => Set<FinancialReversalRecord>();
    public DbSet<VehicleDowntime> VehicleDowntimes => Set<VehicleDowntime>();
    public DbSet<FleetLookupItem> FleetLookupItems => Set<FleetLookupItem>();
    public DbSet<VehiclePrepayment> VehiclePrepayments => Set<VehiclePrepayment>();
    public DbSet<PrepaymentMovement> PrepaymentMovements => Set<PrepaymentMovement>();
    public DbSet<ChartOfAccount> ChartOfAccounts => Set<ChartOfAccount>();
    public DbSet<AccountingPeriod> AccountingPeriods => Set<AccountingPeriod>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalEntryLine> JournalEntryLines => Set<JournalEntryLine>();
    public DbSet<DriverSavingsTransaction> DriverSavingsTransactions => Set<DriverSavingsTransaction>();
    public DbSet<DriverLoan> DriverLoans => Set<DriverLoan>();
    public DbSet<DriverLoanRepayment> DriverLoanRepayments => Set<DriverLoanRepayment>();
    public DbSet<BusinessLoan> BusinessLoans => Set<BusinessLoan>();
    public DbSet<BusinessLoanRepayment> BusinessLoanRepayments => Set<BusinessLoanRepayment>();
    public DbSet<FixedAsset> FixedAssets => Set<FixedAsset>();
    public DbSet<PublicHoliday> PublicHolidays => Set<PublicHoliday>();
    public DbSet<PublicHolidayOccurrenceDecision> PublicHolidayOccurrenceDecisions => Set<PublicHolidayOccurrenceDecision>();
    public DbSet<OwnerNotification> OwnerNotifications => Set<OwnerNotification>();
    public DbSet<DailyDigestLog> DailyDigestLogs => Set<DailyDigestLog>();
    public DbSet<BankStatementImport> BankStatementImports => Set<BankStatementImport>();
    public DbSet<BankStatementLine> BankStatementLines => Set<BankStatementLine>();
    public DbSet<MonthlyBankReconciliation> MonthlyBankReconciliations => Set<MonthlyBankReconciliation>();
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // 1. Owner
        modelBuilder.Entity<Owner>(entity =>
        {
            entity.ToTable("owners");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Username).IsUnique();
            entity.Property(e => e.Username).HasMaxLength(50).IsRequired();
            entity.Property(e => e.PasswordHash).HasMaxLength(255).IsRequired();
            entity.Property(e => e.PasswordSalt).HasMaxLength(255).IsRequired();
            entity.Property(e => e.FullName).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Email).HasMaxLength(100);
            entity.Property(e => e.PhoneNumber).HasMaxLength(20);
        });

        // 2. BankImportBatch
        modelBuilder.Entity<BankImportBatch>(entity =>
        {
            entity.ToTable("bank_import_batches");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.BatchReference).IsUnique();
            entity.Property(e => e.BatchReference).HasMaxLength(60).IsRequired();
            entity.Property(e => e.BankName).HasMaxLength(100).IsRequired();
            entity.Property(e => e.FileName).HasMaxLength(255);
            entity.Property(e => e.ImportedBy).HasMaxLength(50).IsRequired();
            entity.Property(e => e.SourceType).HasConversion<string>().HasMaxLength(30);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(30);
        });

        // 3. BankTransaction
        modelBuilder.Entity<BankTransaction>(entity =>
        {
            entity.ToTable("bank_transactions");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.BankName, e.ExternalTransactionReference });
            entity.HasIndex(e => new { e.SourceChannel, e.ExternalTransactionReference }).IsUnique();
            entity.HasIndex(e => e.TransactionFingerprint);
            entity.HasIndex(e => e.TransactionDate);
            entity.HasIndex(e => e.Status);
            entity.Property(e => e.ExternalTransactionReference).HasMaxLength(100);
            entity.Property(e => e.SourceChannel).HasMaxLength(60).HasDefaultValue("Bank");
            entity.Property(e => e.TransactionFingerprint).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Amount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.TransactionFee).HasPrecision(18, 2).HasDefaultValue(0m);
            entity.Property(e => e.ExternalAccountBalance).HasPrecision(18, 2);
            entity.Property(e => e.Currency).HasMaxLength(10).HasDefaultValue("KES");
            entity.Property(e => e.DepositorName).HasMaxLength(150).IsRequired();
            entity.Property(e => e.OriginalDepositorName).HasMaxLength(255);
            entity.Property(e => e.NormalizedDepositorName).HasMaxLength(150);
            entity.Property(e => e.RawNarration).HasMaxLength(500);
            entity.Property(e => e.BankName).HasMaxLength(100).IsRequired();
            entity.Property(e => e.AccountNumber).HasMaxLength(50);
            entity.Property(e => e.Direction).HasConversion<string>().HasMaxLength(20);
            entity.Property(e => e.TransactionType).HasConversion<string>().HasMaxLength(30);
            entity.Property(e => e.SourceType).HasConversion<string>().HasMaxLength(30);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(30);
            entity.Property(e => e.AutomatedResolutionStatus).HasConversion<string>().HasMaxLength(30);
            entity.Property(e => e.FinalResolutionStatus).HasConversion<string>().HasMaxLength(30);
            entity.Property(e => e.ReviewReason).HasConversion<string>().HasMaxLength(50);
            entity.Property(e => e.ReviewReasonExplanation).HasMaxLength(255);
            entity.Property(e => e.ReversalReason).HasMaxLength(255);
            entity.Property(e => e.ManualCorrectionReason).HasMaxLength(255);
            entity.Property(e => e.OverriddenBy).HasMaxLength(50);
            entity.Property(e => e.PaymentId).IsRequired(false);

            entity.HasOne(e => e.Batch)
                  .WithMany(b => b.Transactions)
                  .HasForeignKey(e => e.BatchId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.RelatedTransaction)
                  .WithMany()
                  .HasForeignKey(e => e.RelatedTransactionId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // 4. Route
        modelBuilder.Entity<Route>(entity =>
        {
            entity.ToTable("routes");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.RouteName).HasMaxLength(100).IsRequired();
            entity.Property(e => e.StartingPoint).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Destination).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(255);
            entity.Property(e => e.Sacco).HasMaxLength(100);
            entity.Property(e => e.StandardDailyTarget).HasPrecision(18, 2);
            entity.Property(e => e.Status).HasMaxLength(20);
        });

        // 5. Vehicle
        modelBuilder.Entity<Vehicle>(entity =>
        {
            entity.ToTable("vehicles");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.RegistrationNumber).IsUnique();
            entity.Property(e => e.RegistrationNumber).HasMaxLength(20).IsRequired();
            entity.Property(e => e.Make).HasMaxLength(50).IsRequired();
            entity.Property(e => e.Model).HasMaxLength(50).IsRequired();
            entity.Property(e => e.ChassisNumber).HasMaxLength(50);
            entity.Property(e => e.EngineNumber).HasMaxLength(50);
            entity.Property(e => e.Sacco).HasMaxLength(100);
            entity.Property(e => e.VehicleType).HasMaxLength(30);
            entity.Property(e => e.ExpectedDailyRemittance).HasPrecision(18, 2);
            entity.Property(e => e.ExpectedWeeklyRemittance).HasPrecision(18, 2);
            entity.Property(e => e.PurchasePrice).HasPrecision(18, 2);
            entity.Property(e => e.SalePriceKes).HasPrecision(18, 2);
            entity.Property(e => e.BuyerName).HasMaxLength(150);
            entity.Property(e => e.DisposalReference).HasMaxLength(200);
            entity.Property(e => e.DisposedByUserId).HasMaxLength(100);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(30);

            entity.HasOne(e => e.Route)
                  .WithMany(r => r.Vehicles)
                  .HasForeignKey(e => e.RouteId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // 6. Driver
        modelBuilder.Entity<Driver>(entity =>
        {
            entity.ToTable("drivers");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.NationalId).IsUnique();
            entity.Property(e => e.FullName).HasMaxLength(100).IsRequired();
            entity.Property(e => e.NationalId).HasMaxLength(20).IsRequired();
            entity.Property(e => e.PhoneNumber).HasMaxLength(20).IsRequired();
            entity.Property(e => e.AlternativePhone).HasMaxLength(20);
            entity.Property(e => e.Address).HasMaxLength(255);
            entity.Property(e => e.PhotoUrl).HasMaxLength(500);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(e => e.RoutineDayOff).HasConversion<int?>();
        });

        // 6b. DriverComplianceRecord
        modelBuilder.Entity<DriverComplianceRecord>(entity =>
        {
            entity.ToTable("driver_compliance_records");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.DocumentType).HasMaxLength(100).IsRequired();
            entity.Property(e => e.ReferenceNumber).HasMaxLength(100).IsRequired(false);
            entity.Property(e => e.Status).HasMaxLength(20).IsRequired();
            entity.Property(e => e.Notes).HasMaxLength(500);
            entity.Property(e => e.DocumentUrl).HasMaxLength(500);

            entity.HasOne(e => e.Driver)
                  .WithMany(d => d.ComplianceRecords)
                  .HasForeignKey(e => e.DriverId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // 7. DriverPaymentName
        modelBuilder.Entity<DriverPaymentName>(entity =>
        {
            entity.ToTable("driver_payment_names");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.NormalizedName).IsUnique();
            entity.Property(e => e.RecognizedName).HasMaxLength(150).IsRequired();
            entity.Property(e => e.NormalizedName).HasMaxLength(150).IsRequired();

            entity.HasOne(e => e.Driver)
                  .WithMany(d => d.PaymentNames)
                  .HasForeignKey(e => e.DriverId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // 8. DriverVehicleAssignment
        modelBuilder.Entity<DriverVehicleAssignment>(entity =>
        {
            entity.ToTable("driver_vehicle_assignments");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.DriverId, e.StartDate, e.EndDate });
            entity.HasIndex(e => new { e.VehicleId, e.StartDate, e.EndDate });
            entity.Property(e => e.DailyTarget).HasPrecision(18, 2);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(e => e.IsCoDriver).HasDefaultValue(false);
            entity.Property(e => e.ShiftType).HasConversion<string>().HasMaxLength(30).HasDefaultValue(ShiftType.FullDay);
            entity.Property(e => e.CreatedBy).HasMaxLength(100);
            entity.Property(e => e.UpdatedBy).HasMaxLength(100);

            entity.HasOne(e => e.Driver)
                  .WithMany(d => d.Assignments)
                  .HasForeignKey(e => e.DriverId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Vehicle)
                  .WithMany(v => v.Assignments)
                  .HasForeignKey(e => e.VehicleId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // 9. Payment
        modelBuilder.Entity<Payment>(entity =>
        {
            entity.ToTable("payments");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.BankTransactionId).IsUnique();
            entity.HasIndex(e => new { e.VehicleId, e.PaymentDate });
            entity.HasIndex(e => new { e.DriverId, e.PaymentDate });
            entity.Property(e => e.Amount).HasPrecision(18, 2);
            entity.Property(e => e.MatchingMethod).HasConversion<string>().HasMaxLength(50);
            entity.Property(e => e.MatchingConfidence).HasConversion<string>().HasMaxLength(30);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(30);

            entity.HasOne(e => e.BankTransaction)
                  .WithOne(bt => bt.Payment)
                  .HasForeignKey<Payment>(e => e.BankTransactionId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Driver)
                  .WithMany(d => d.Payments)
                  .HasForeignKey(e => e.DriverId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Vehicle)
                  .WithMany(v => v.Payments)
                  .HasForeignKey(e => e.VehicleId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // 10. PaymentMatchReview
        modelBuilder.Entity<PaymentMatchReview>(entity =>
        {
            entity.ToTable("payment_match_reviews");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ConfidenceScore).HasPrecision(5, 2);
            entity.Property(e => e.ReviewedBy).HasMaxLength(50);
            entity.Property(e => e.ReviewType).HasConversion<string>().HasMaxLength(50);

            entity.HasOne(e => e.BankTransaction)
                  .WithMany(bt => bt.Reviews)
                  .HasForeignKey(e => e.BankTransactionId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Payment)
                  .WithMany()
                  .HasForeignKey(e => e.PaymentId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.CandidateDriver)
                  .WithMany()
                  .HasForeignKey(e => e.CandidateDriverId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.AssignedDriver)
                  .WithMany()
                  .HasForeignKey(e => e.AssignedDriverId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.AssignedVehicle)
                  .WithMany()
                  .HasForeignKey(e => e.AssignedVehicleId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // 11. DailyRemittance
        modelBuilder.Entity<DailyRemittance>(entity =>
        {
            entity.ToTable("daily_remittances");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.VehicleId, e.RemittanceDate }).IsUnique();
            entity.Property(e => e.OriginalTarget).HasPrecision(18, 2);
            entity.Property(e => e.ExpectedAmount).HasPrecision(18, 2);
            entity.Property(e => e.CachedAllocatedAmount).HasPrecision(18, 2);
            entity.Property(e => e.ActualRemittedAmount).HasPrecision(18, 2).HasDefaultValue(0m);
            entity.Property(e => e.IsHolidayDecisionPending).HasDefaultValue(false);
            entity.Property(e => e.DayStatus).HasConversion<string>().HasMaxLength(20);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(30);

            entity.HasOne(e => e.Vehicle)
                  .WithMany(v => v.DailyRemittances)
                  .HasForeignKey(e => e.VehicleId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Driver)
                  .WithMany()
                  .HasForeignKey(e => e.DriverId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // 11b. DailyRemittanceAdjustment
        modelBuilder.Entity<DailyRemittanceAdjustment>(entity =>
        {
            entity.ToTable("daily_remittance_adjustments");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.DailyRemittanceId);
            entity.Property(e => e.AmountAdjustment).HasPrecision(18, 2);
            entity.Property(e => e.Reason).HasMaxLength(255).IsRequired();
            entity.Property(e => e.AdjustedBy).HasMaxLength(50);

            entity.HasOne(e => e.DailyRemittance)
                  .WithMany(dr => dr.Adjustments)
                  .HasForeignKey(e => e.DailyRemittanceId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // 11c. DailyRemittanceDriverShift
        modelBuilder.Entity<DailyRemittanceDriverShift>(entity =>
        {
            entity.ToTable("daily_remittance_driver_shifts");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.DailyRemittanceId);
            entity.HasIndex(e => e.DriverId);
            entity.Property(e => e.ShiftType).HasConversion<string>().HasMaxLength(30).IsRequired();
            entity.Property(e => e.ScheduleStatus).HasConversion<string>().HasMaxLength(30).HasDefaultValue(ScheduleStatus.Scheduled);
            entity.Property(e => e.IndicativeTarget).HasPrecision(18, 2);
            entity.Property(e => e.IsDayOff).HasDefaultValue(false);
            entity.Property(e => e.DayOffType).HasMaxLength(30);
            entity.Property(e => e.OccurrenceReason).HasMaxLength(255);
            entity.Property(e => e.IsReplacementDriver).HasDefaultValue(false);
            entity.Property(e => e.HolidayWorkOutcome).HasConversion<string>().HasMaxLength(30).HasDefaultValue(HolidayWorkOutcome.NotApplicable);
            entity.Property(e => e.Notes).HasMaxLength(255);

            entity.HasOne(e => e.DailyRemittance)
                  .WithMany(dr => dr.DriverShifts)
                  .HasForeignKey(e => e.DailyRemittanceId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Driver)
                  .WithMany()
                  .HasForeignKey(e => e.DriverId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // 12. PaymentAllocation
        modelBuilder.Entity<PaymentAllocation>(entity =>
        {
            entity.ToTable("payment_allocations");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.PaymentId);
            entity.HasIndex(e => e.VehiclePrepaymentId);
            entity.Property(e => e.IsRevenueRecognized).HasDefaultValue(false);

            entity.HasOne(e => e.VehiclePrepayment)
                  .WithMany(vp => vp.Allocations)
                  .HasForeignKey(e => e.VehiclePrepaymentId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => e.DailyRemittanceId);
            entity.HasIndex(e => new { e.PaymentId, e.DailyRemittanceId });
            entity.Property(e => e.AllocatedAmount).HasPrecision(18, 2);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(e => e.ReversedBy).HasMaxLength(50);
            entity.Property(e => e.ReversalReason).HasMaxLength(255);
            entity.Property(e => e.Notes).HasMaxLength(255);

            entity.HasOne(e => e.Payment)
                  .WithMany(p => p.Allocations)
                  .HasForeignKey(e => e.PaymentId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.DailyRemittance)
                  .WithMany(dr => dr.Allocations)
                  .HasForeignKey(e => e.DailyRemittanceId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // 13. Expense
        modelBuilder.Entity<Expense>(entity =>
        {
            entity.ToTable("expenses");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.ExpenseScope, e.ExpenseDate });
            entity.HasIndex(e => new { e.VehicleId, e.ExpenseDate });
            entity.Property(e => e.Amount).HasPrecision(18, 2);
            entity.Property(e => e.Description).HasMaxLength(255).IsRequired();
            entity.Property(e => e.PaymentMethod).HasMaxLength(50);
            entity.Property(e => e.Reference).HasMaxLength(100);
            entity.Property(e => e.Supplier).HasMaxLength(100);
            entity.Property(e => e.ReceiptPath).HasMaxLength(255);
            entity.Property(e => e.ExpenseScope).HasConversion<string>().HasMaxLength(30);
            entity.Property(e => e.Category).HasConversion<string>().HasMaxLength(50);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(e => e.VoidReason).HasMaxLength(255);
            entity.Property(e => e.VoidedBy).HasMaxLength(50);
            entity.Property(e => e.FuelLitres).HasPrecision(18, 2);
            entity.Property(e => e.PricePerLitre).HasPrecision(18, 2);

            entity.HasOne(e => e.Vehicle)
                  .WithMany(v => v.Expenses)
                  .HasForeignKey(e => e.VehicleId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // 14. MaintenanceRecord
        modelBuilder.Entity<MaintenanceRecord>(entity =>
        {
            entity.ToTable("maintenance_records");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.ExpenseId).IsUnique();
            entity.Property(e => e.Cost).HasPrecision(18, 2);
            entity.Property(e => e.Garage).HasMaxLength(100);
            entity.Property(e => e.InvoiceNumber).HasMaxLength(50);
            entity.Property(e => e.TechnicianNotes).HasMaxLength(500);
            entity.Property(e => e.MaintenanceType).HasConversion<string>().HasMaxLength(50);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(30);
            entity.Property(e => e.ShiftImpactMode).HasConversion<string>().HasMaxLength(40).HasDefaultValue(ShiftImpactMode.NoShiftImpact);
            entity.Property(e => e.ImpactStartDate).HasColumnType("date");
            entity.Property(e => e.ImpactEndDate).HasColumnType("date");
            entity.Property(e => e.AdjustedExpectedAmount).HasPrecision(18, 2);

            entity.HasOne(e => e.Vehicle)
                  .WithMany(v => v.MaintenanceRecords)
                  .HasForeignKey(e => e.VehicleId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Expense)
                  .WithMany()
                  .HasForeignKey(e => e.ExpenseId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // 15. VehicleDocument
        modelBuilder.Entity<VehicleDocument>(entity =>
        {
            entity.ToTable("vehicle_documents");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.ExpiryDate);
            entity.Property(e => e.DocumentName).HasMaxLength(100).IsRequired();
            entity.Property(e => e.DocumentNumber).HasMaxLength(100);
            entity.Property(e => e.FilePath).HasMaxLength(255);
            entity.Property(e => e.DocumentType).HasConversion<string>().HasMaxLength(50);

            entity.HasOne(e => e.Vehicle)
                  .WithMany(v => v.Documents)
                  .HasForeignKey(e => e.VehicleId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // 16. Notification
        modelBuilder.Entity<Notification>(entity =>
        {
            entity.ToTable("notifications");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.IsRead);
            entity.Property(e => e.Title).HasMaxLength(150).IsRequired();
            entity.Property(e => e.RelatedEntity).HasMaxLength(50);
            entity.Property(e => e.NotificationType).HasConversion<string>().HasMaxLength(50);
            entity.Property(e => e.Severity).HasConversion<string>().HasMaxLength(20);
        });

        // 17. AuditLog
        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.ToTable("audit_logs");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Timestamp);
            entity.Property(e => e.Action).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Entity).HasMaxLength(50).IsRequired();
            entity.Property(e => e.EntityId).HasMaxLength(50);
            entity.Property(e => e.PerformedBy).HasMaxLength(50);
            entity.Property(e => e.MetadataJson).HasColumnType("longtext");
        });

        // 18. SystemSetting
        modelBuilder.Entity<SystemSetting>(entity =>
        {
            entity.ToTable("system_settings");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.SettingKey).IsUnique();
            entity.Property(e => e.SettingKey).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Category).HasMaxLength(50);
            entity.Property(e => e.Description).HasMaxLength(255);
        });

        // 19. FinancialReversalRecord
        modelBuilder.Entity<FinancialReversalRecord>(entity =>
        {
            entity.ToTable("financial_reversal_records");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.ReversalReferenceNumber).IsUnique();
            entity.HasIndex(e => e.IdempotencyKey).IsUnique();
            entity.HasIndex(e => new { e.EntityType, e.EntityId });
            entity.HasIndex(e => e.ReversalDate);

            entity.Property(e => e.ReversalReferenceNumber).HasMaxLength(64).IsRequired();
            entity.Property(e => e.EntityType).HasConversion<string>().HasMaxLength(30).IsRequired();
            entity.Property(e => e.ActionType).HasConversion<string>().HasMaxLength(30).IsRequired();
            entity.Property(e => e.OriginalAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.ReversedAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.RemainingEffectiveAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.Currency).HasMaxLength(10).HasDefaultValue("KES");
            entity.Property(e => e.ReasonCategory).HasConversion<string>().HasMaxLength(40).IsRequired();
            entity.Property(e => e.ReasonDescription).HasMaxLength(500).IsRequired();
            entity.Property(e => e.InitiatedBy).HasMaxLength(100).IsRequired();
            entity.Property(e => e.AuthorizedBy).HasMaxLength(100);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(e => e.RelatedReversalReference).HasMaxLength(100);
            entity.Property(e => e.IdempotencyKey).HasMaxLength(128).IsRequired();
            entity.Property(e => e.FinancialImpactSummary).HasMaxLength(2000);
        });

        // 20. VehicleDowntime
        modelBuilder.Entity<VehicleDowntime>(entity =>
        {
            entity.ToTable("vehicle_downtimes");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.VehicleId, e.StartDate });
            entity.HasIndex(e => e.Status);

            entity.Property(e => e.DowntimeType).HasMaxLength(50).IsRequired();
            entity.Property(e => e.Reason).HasMaxLength(255).IsRequired();
            entity.Property(e => e.ReductionPercentage).HasPrecision(5, 2).HasDefaultValue(100m);
            entity.Property(e => e.Status).HasMaxLength(30).IsRequired().HasDefaultValue("Active");
            entity.Property(e => e.ResolvedBy).HasMaxLength(100);
            entity.Property(e => e.ResolutionNotes).HasMaxLength(500);
            entity.Property(e => e.Notes).HasMaxLength(500);

            entity.HasOne(e => e.Vehicle)
                  .WithMany(v => v.Downtimes)
                  .HasForeignKey(e => e.VehicleId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.MaintenanceRecord)
                  .WithMany()
                  .HasForeignKey(e => e.MaintenanceRecordId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // 21. FleetLookupItem
        modelBuilder.Entity<FleetLookupItem>(entity =>
        {
            entity.ToTable("fleet_lookup_items");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Category);
            entity.HasIndex(e => new { e.Category, e.Code }).IsUnique();
            entity.Property(e => e.Category).HasMaxLength(50).IsRequired();
            entity.Property(e => e.Code).HasMaxLength(100).IsRequired();
            entity.Property(e => e.DisplayName).HasMaxLength(150).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.MetadataJson).HasMaxLength(1000);
            entity.Property(e => e.SortOrder).HasDefaultValue(0);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.IsSystemDefault).HasDefaultValue(false);
        });

        // 22. VehiclePrepayment
        modelBuilder.Entity<VehiclePrepayment>(entity =>
        {
            entity.ToTable("vehicle_prepayments");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.PrepaymentReference).IsUnique();
            entity.HasIndex(e => e.VehicleId);
            entity.HasIndex(e => e.SourcePaymentId);
            entity.HasIndex(e => e.Status);

            entity.Property(e => e.PrepaymentReference).HasMaxLength(40).IsRequired();
            entity.Property(e => e.PaymentMethod).HasMaxLength(20).IsRequired();
            entity.Property(e => e.OriginalAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.AvailableAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.AppliedAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.RecognizedAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.RefundedAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.ReversedAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.LiabilityBalance).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.Currency).HasMaxLength(10).HasDefaultValue("KES").IsRequired();
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
            entity.Property(e => e.LiabilityAccountCode).HasMaxLength(20).HasDefaultValue("2120").IsRequired();
            entity.Property(e => e.RevenueAccountCode).HasMaxLength(20).HasDefaultValue("4010").IsRequired();
            entity.Property(e => e.Notes).HasMaxLength(500);
            entity.Property(e => e.CreatedBy).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Version).IsConcurrencyToken().HasDefaultValue(1);

            entity.HasOne(e => e.Vehicle)
                  .WithMany()
                  .HasForeignKey(e => e.VehicleId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Driver)
                  .WithMany()
                  .HasForeignKey(e => e.DriverId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.SourcePayment)
                  .WithMany()
                  .HasForeignKey(e => e.SourcePaymentId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // 23. PrepaymentMovement (Append-Only)
        modelBuilder.Entity<PrepaymentMovement>(entity =>
        {
            entity.ToTable("prepayment_movements");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.VehiclePrepaymentId, e.MovementSequence }).IsUnique();
            entity.HasIndex(e => e.IdempotencyKey).IsUnique();
            entity.HasIndex(e => e.MovementType);
            entity.HasIndex(e => e.EffectiveOperatingDate);
            entity.HasIndex(e => e.RelatedPaymentId);
            entity.HasIndex(e => e.RelatedPaymentAllocationId);
            entity.HasIndex(e => e.RelatedDailyRemittanceId);

            entity.Property(e => e.MovementType).HasConversion<string>().HasMaxLength(40).IsRequired();
            entity.Property(e => e.Amount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.AvailableAfter).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.AppliedAfter).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.RecognizedAfter).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.RefundedAfter).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.ReversedAfter).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.LiabilityAfter).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.DebitAccountCode).HasMaxLength(20);
            entity.Property(e => e.CreditAccountCode).HasMaxLength(20);
            entity.Property(e => e.Reference).HasMaxLength(100);
            entity.Property(e => e.Explanation).HasMaxLength(500).IsRequired();
            entity.Property(e => e.Actor).HasMaxLength(100).IsRequired();
            entity.Property(e => e.IdempotencyKey).HasMaxLength(128);

            entity.HasOne(e => e.VehiclePrepayment)
                  .WithMany(vp => vp.Movements)
                  .HasForeignKey(e => e.VehiclePrepaymentId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.RelatedPayment)
                  .WithMany()
                  .HasForeignKey(e => e.RelatedPaymentId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.RelatedPaymentAllocation)
                  .WithMany()
                  .HasForeignKey(e => e.RelatedPaymentAllocationId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.RelatedDailyRemittance)
                  .WithMany()
                  .HasForeignKey(e => e.RelatedDailyRemittanceId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.RelatedReversal)
                  .WithMany()
                  .HasForeignKey(e => e.RelatedReversalId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // 25. ChartOfAccount
        modelBuilder.Entity<ChartOfAccount>(entity =>
        {
            entity.ToTable("chart_of_accounts");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Code).IsUnique();
            entity.HasIndex(e => e.Category);
            entity.Property(e => e.Code).HasMaxLength(20).IsRequired();
            entity.Property(e => e.Name).HasMaxLength(120).IsRequired();
            entity.Property(e => e.Category).HasConversion<string>().HasMaxLength(30).IsRequired();
            entity.Property(e => e.SubCategory).HasMaxLength(60).IsRequired();
            entity.Property(e => e.NormalBalance).HasConversion<string>().HasMaxLength(15).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(300);
        });

        // 26. AccountingPeriod
        modelBuilder.Entity<AccountingPeriod>(entity =>
        {
            entity.ToTable("accounting_periods");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.PeriodCode).IsUnique();
            entity.HasIndex(e => new { e.StartDate, e.EndDate });
            entity.Property(e => e.PeriodCode).HasMaxLength(20).IsRequired();
            entity.Property(e => e.Name).HasMaxLength(80).IsRequired();
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(e => e.ClosedBy).HasMaxLength(80);
            entity.Property(e => e.ReopenedBy).HasMaxLength(80);
            entity.Property(e => e.Notes).HasMaxLength(500);
        });

        // 27. JournalEntry
        modelBuilder.Entity<JournalEntry>(entity =>
        {
            entity.ToTable("journal_entries");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.JournalReference).IsUnique();
            entity.HasIndex(e => e.IdempotencyKey).IsUnique();
            entity.HasIndex(e => e.AccountingDate);
            entity.HasIndex(e => new { e.SourceType, e.SourceRecordId });
            entity.HasIndex(e => e.Status);

            entity.Property(e => e.JournalReference).HasMaxLength(40).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(300).IsRequired();
            entity.Property(e => e.SourceType).HasConversion<string>().HasMaxLength(40).IsRequired();
            entity.Property(e => e.SourceRecordId).HasMaxLength(80).IsRequired();
            entity.Property(e => e.IdempotencyKey).HasMaxLength(128);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(e => e.ReversalReason).HasMaxLength(300);
            entity.Property(e => e.CreatedBy).HasMaxLength(80).IsRequired();
            entity.Property(e => e.PostedBy).HasMaxLength(80);
            entity.Property(e => e.Version).IsConcurrencyToken();

            entity.HasOne(e => e.AccountingPeriod)
                  .WithMany(p => p.JournalEntries)
                  .HasForeignKey(e => e.AccountingPeriodId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.ReversedJournalEntry)
                  .WithMany()
                  .HasForeignKey(e => e.ReversedJournalEntryId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // 28. JournalEntryLine
        modelBuilder.Entity<JournalEntryLine>(entity =>
        {
            entity.ToTable("journal_entry_lines");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.JournalEntryId, e.LineNumber }).IsUnique();
            entity.HasIndex(e => e.AccountId);
            entity.HasIndex(e => e.VehicleId);

            entity.Property(e => e.DebitAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.CreditAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(250);

            entity.HasOne(e => e.JournalEntry)
                  .WithMany(j => j.Lines)
                  .HasForeignKey(e => e.JournalEntryId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Account)
                  .WithMany(a => a.JournalLines)
                  .HasForeignKey(e => e.AccountId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Vehicle)
                  .WithMany()
                  .HasForeignKey(e => e.VehicleId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Driver)
                  .WithMany()
                  .HasForeignKey(e => e.DriverId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // 29. DriverSavingsTransaction
        modelBuilder.Entity<DriverSavingsTransaction>(entity =>
        {
            entity.ToTable("driver_savings_transactions");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Reference).IsUnique();
            entity.HasIndex(e => e.DriverId);
            entity.Property(e => e.MovementType).HasConversion<string>().HasMaxLength(30).IsRequired();
            entity.Property(e => e.Amount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.PaymentMethod).HasMaxLength(30).IsRequired();
            entity.Property(e => e.Reference).HasMaxLength(80).IsRequired();
            entity.Property(e => e.Notes).HasMaxLength(300);

            entity.HasOne(e => e.Driver)
                  .WithMany()
                  .HasForeignKey(e => e.DriverId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // 30. DriverLoan
        modelBuilder.Entity<DriverLoan>(entity =>
        {
            entity.ToTable("driver_loans");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.LoanReference).IsUnique();
            entity.HasIndex(e => e.DriverId);
            entity.Property(e => e.LoanReference).HasMaxLength(40).IsRequired();
            entity.Property(e => e.PrincipalAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.InterestRatePercent).HasPrecision(5, 2).IsRequired();
            entity.Property(e => e.OutstandingPrincipal).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.PaymentMethod).HasMaxLength(30).IsRequired();
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(e => e.Notes).HasMaxLength(300);

            entity.HasOne(e => e.Driver)
                  .WithMany()
                  .HasForeignKey(e => e.DriverId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // 31. DriverLoanRepayment
        modelBuilder.Entity<DriverLoanRepayment>(entity =>
        {
            entity.ToTable("driver_loan_repayments");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Reference).IsUnique();
            entity.Property(e => e.PrincipalPaid).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.InterestPaid).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.PaymentMethod).HasMaxLength(30).IsRequired();
            entity.Property(e => e.Reference).HasMaxLength(80).IsRequired();

            entity.HasOne(e => e.DriverLoan)
                  .WithMany(l => l.Repayments)
                  .HasForeignKey(e => e.DriverLoanId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // 32. BusinessLoan
        modelBuilder.Entity<BusinessLoan>(entity =>
        {
            entity.ToTable("business_loans");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.LoanReference).IsUnique();
            entity.Property(e => e.LoanReference).HasMaxLength(40).IsRequired();
            entity.Property(e => e.LenderName).HasMaxLength(120).IsRequired();
            entity.Property(e => e.PrincipalAmount).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.OutstandingPrincipal).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.InterestRatePercent).HasPrecision(5, 2).IsRequired();
            entity.Property(e => e.PaymentMethod).HasMaxLength(30).IsRequired();
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(e => e.Notes).HasMaxLength(300);

            entity.HasOne(e => e.Vehicle)
                  .WithMany()
                  .HasForeignKey(e => e.VehicleId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // 33. BusinessLoanRepayment
        modelBuilder.Entity<BusinessLoanRepayment>(entity =>
        {
            entity.ToTable("business_loan_repayments");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Reference).IsUnique();
            entity.Property(e => e.PrincipalPaid).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.InterestPaid).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.PaymentMethod).HasMaxLength(30).IsRequired();
            entity.Property(e => e.Reference).HasMaxLength(80).IsRequired();

            entity.HasOne(e => e.BusinessLoan)
                  .WithMany(l => l.Repayments)
                  .HasForeignKey(e => e.BusinessLoanId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // 34. FixedAsset
        modelBuilder.Entity<FixedAsset>(entity =>
        {
            entity.ToTable("fixed_assets");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.AssetCode).IsUnique();
            entity.Property(e => e.AssetCode).HasMaxLength(40).IsRequired();
            entity.Property(e => e.Name).HasMaxLength(120).IsRequired();
            entity.Property(e => e.AcquisitionCost).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.SalvageValue).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.AccumulatedDepreciation).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.DisposalProceeds).HasPrecision(18, 2);
            entity.Property(e => e.PaymentMethod).HasMaxLength(30).IsRequired();
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20).IsRequired();

            entity.HasOne(e => e.Vehicle)
                  .WithMany()
                  .HasForeignKey(e => e.VehicleId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // 35. PublicHoliday
        modelBuilder.Entity<PublicHoliday>(entity =>
        {
            entity.ToTable("public_holidays");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Date).HasColumnType("date").IsRequired();
            entity.Property(e => e.Name).HasMaxLength(120).IsRequired();
            entity.Property(e => e.Notes).HasMaxLength(500);
            entity.HasIndex(e => new { e.Date, e.IsRecurringAnnual }).IsUnique();
        });

        // 35b. PublicHolidayOccurrenceDecision
        modelBuilder.Entity<PublicHolidayOccurrenceDecision>(entity =>
        {
            entity.ToTable("public_holiday_occurrence_decisions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.HolidayDate).HasColumnType("date").IsRequired();
            entity.Property(e => e.DecisionStatus).HasConversion<string>().HasMaxLength(30).IsRequired();
            entity.Property(e => e.TargetPercentage).HasPrecision(5, 2);
            entity.Property(e => e.FallbackApplied).HasDefaultValue(false);
            entity.Property(e => e.Notes).HasMaxLength(500);
            entity.Property(e => e.DecidedByUserId).HasMaxLength(100);
            entity.HasIndex(e => new { e.PublicHolidayId, e.HolidayDate }).IsUnique();

            entity.HasOne(e => e.PublicHoliday)
                  .WithMany(h => h.OccurrenceDecisions)
                  .HasForeignKey(e => e.PublicHolidayId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // 35c. OwnerNotification
        modelBuilder.Entity<OwnerNotification>(entity =>
        {
            entity.ToTable("owner_notifications");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.NotificationType).HasMaxLength(60).IsRequired();
            entity.Property(e => e.Title).HasMaxLength(200).IsRequired();
            entity.Property(e => e.Message).HasMaxLength(1000).IsRequired();
            entity.Property(e => e.Severity).HasConversion<string>().HasMaxLength(30).IsRequired();
            entity.Property(e => e.HolidayDate).HasColumnType("date");
            entity.Property(e => e.ActionUrl).HasMaxLength(200);
            entity.Property(e => e.Status).HasMaxLength(30).IsRequired();
            entity.Property(e => e.IsRead).HasDefaultValue(false);
            entity.Property(e => e.ResolvedByUserId).HasMaxLength(100);
            entity.Property(e => e.DeduplicationKey).HasMaxLength(120).IsRequired();
            entity.HasIndex(e => e.DeduplicationKey).IsUnique();
            entity.HasIndex(e => new { e.Status, e.HolidayDate });

            entity.HasOne(e => e.PublicHoliday)
                  .WithMany()
                  .HasForeignKey(e => e.PublicHolidayId)
                  .IsRequired(false)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // 36. DailyDigestLog
        modelBuilder.Entity<DailyDigestLog>(entity =>
        {
            entity.ToTable("daily_digest_logs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.DigestDate).HasColumnType("date").IsRequired();
            entity.Property(e => e.Channel).HasMaxLength(80).IsRequired();
            entity.Property(e => e.SummaryJson).HasColumnType("longtext").IsRequired();
            entity.HasIndex(e => e.DigestDate).IsUnique();
        });

        // 37. WebhookAuditLog
        modelBuilder.Entity<WebhookAuditLog>(entity =>
        {
            entity.ToTable("webhook_audit_logs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.SourceChannel).HasMaxLength(60).IsRequired();
            entity.Property(e => e.Endpoint).HasMaxLength(120).IsRequired();
            entity.Property(e => e.EventType).HasMaxLength(40).IsRequired();
            entity.Property(e => e.ExternalTransactionId).HasMaxLength(100);
            entity.Property(e => e.Outcome).HasMaxLength(40).IsRequired();
            entity.Property(e => e.RawPayload).HasColumnType("longtext").IsRequired();
            entity.Property(e => e.ErrorMessage).HasMaxLength(500);
            entity.Property(e => e.RemoteIp).HasMaxLength(64);
            entity.HasIndex(e => new { e.SourceChannel, e.ExternalTransactionId });
            entity.HasIndex(e => e.CreatedAt);
        });

        modelBuilder.Entity<Driver>(entity =>
        {
            entity.Property(e => e.AutoDeductLoanAmount).HasPrecision(18, 2);
            entity.Property(e => e.AutoDeductSavingsAmount).HasPrecision(18, 2);
            entity.Property(e => e.DriverType).HasConversion<string>().HasMaxLength(20).HasDefaultValue(DriverType.PSV);
            entity.Property(e => e.LicenseIssueDate).HasColumnType("date");
            entity.Property(e => e.LicenseClasses).HasMaxLength(50);
            entity.Property(e => e.ExperienceNotes).HasMaxLength(500);
            entity.HasOne(e => e.PrimaryRoute)
                  .WithMany()
                  .HasForeignKey(e => e.PrimaryRouteId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Vehicle>(entity =>
        {
            entity.Property(e => e.CurrentOdometerKm).HasPrecision(18, 1);
            entity.Property(e => e.InsuranceExpiry).HasColumnType("date");
            entity.Property(e => e.NtsaInspectionExpiry).HasColumnType("date");
            entity.Property(e => e.PsvLicenseExpiry).HasColumnType("date");
            entity.Property(e => e.SpeedGovernorExpiry).HasColumnType("date");
            entity.Property(e => e.InsuranceProvider).HasMaxLength(120);
            entity.Property(e => e.PolicyNumber).HasMaxLength(80);
        });

        modelBuilder.Entity<DriverRouteAssignment>(entity =>
        {
            entity.ToTable("driver_route_assignments");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Notes).HasMaxLength(500);
            entity.HasIndex(e => new { e.DriverId, e.IsActive });
            entity.HasOne(e => e.Driver)
                  .WithMany(d => d.RouteAssignments)
                  .HasForeignKey(e => e.DriverId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Route)
                  .WithMany()
                  .HasForeignKey(e => e.RouteId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Vehicle)
                  .WithMany()
                  .HasForeignKey(e => e.VehicleId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<DriverIncident>(entity =>
        {
            entity.ToTable("driver_incidents");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.IncidentDate).HasColumnType("date").IsRequired();
            entity.Property(e => e.Category).HasConversion<string>().HasMaxLength(40).IsRequired();
            entity.Property(e => e.Severity).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(e => e.ActionTaken).HasConversion<string>().HasMaxLength(30).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(1000).IsRequired();
            entity.Property(e => e.ResolutionNotes).HasMaxLength(500);
            entity.Property(e => e.FineOrDamageAmount).HasPrecision(18, 2);
            entity.Property(e => e.CreatedBy).HasMaxLength(100);
            entity.HasIndex(e => new { e.DriverId, e.IncidentDate });
            entity.HasOne(e => e.Driver)
                  .WithMany(d => d.Incidents)
                  .HasForeignKey(e => e.DriverId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Vehicle)
                  .WithMany()
                  .HasForeignKey(e => e.VehicleId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<VehicleMileageLog>(entity =>
        {
            entity.ToTable("vehicle_mileage_logs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.WeekStartDate).HasColumnType("date").IsRequired();
            entity.Property(e => e.WeekEndDate).HasColumnType("date").IsRequired();
            entity.Property(e => e.OpeningOdometerKm).HasPrecision(18, 1);
            entity.Property(e => e.ClosingOdometerKm).HasPrecision(18, 1);
            entity.Property(e => e.DistanceCoveredKm).HasPrecision(18, 1);
            entity.Property(e => e.Notes).HasMaxLength(500);
            entity.Property(e => e.RecordedBy).HasMaxLength(100);
            entity.HasIndex(e => new { e.VehicleId, e.WeekStartDate, e.WeekEndDate });
            entity.HasOne(e => e.Vehicle)
                  .WithMany(v => v.MileageLogs)
                  .HasForeignKey(e => e.VehicleId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.PrimaryDriver)
                  .WithMany()
                  .HasForeignKey(e => e.PrimaryDriverId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<BankStatementImport>(entity =>
        {
            entity.ToTable("bank_statement_imports");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.BankAccountName).HasMaxLength(120).IsRequired();
            entity.Property(e => e.FileName).HasMaxLength(255).IsRequired();
            entity.Property(e => e.FileFormat).HasMaxLength(16).IsRequired();
            entity.Property(e => e.DateRangeStart).HasColumnType("date");
            entity.Property(e => e.DateRangeEnd).HasColumnType("date");
            entity.Property(e => e.OpeningBalanceKes).HasPrecision(18, 2);
            entity.Property(e => e.ClosingBalanceKes).HasPrecision(18, 2);
            entity.Property(e => e.UploadedByUserId).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Status).HasMaxLength(24).IsRequired();
            entity.Property(e => e.FinalizedByUserId).HasMaxLength(100);
            entity.Property(e => e.FinalizedByUserName).HasMaxLength(120);
            entity.HasIndex(e => new { e.BankAccountId, e.UploadedAtUtc });
            entity.HasIndex(e => new { e.BankAccountId, e.StatementYear, e.StatementMonth });
        });

        modelBuilder.Entity<BankStatementLine>(entity =>
        {
            entity.ToTable("bank_statement_lines");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.TransactionDate).HasColumnType("date").IsRequired();
            entity.Property(e => e.ValueDate).HasColumnType("date");
            entity.Property(e => e.Reference).HasMaxLength(120);
            entity.Property(e => e.NormalizedReference).HasMaxLength(120);
            entity.Property(e => e.TransactionType).HasMaxLength(120);
            entity.Property(e => e.Description).HasMaxLength(500).IsRequired();
            entity.Property(e => e.CounterpartyName).HasMaxLength(200);
            entity.Property(e => e.Direction).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(e => e.AmountKes).HasPrecision(18, 2).IsRequired();
            entity.Property(e => e.RunningBalanceKes).HasPrecision(18, 2);
            entity.Property(e => e.FingerprintHash).HasMaxLength(64).IsRequired();
            entity.Property(e => e.MatchStatus).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.Property(e => e.MatchConfidence).HasPrecision(5, 2);
            entity.Property(e => e.HintVehicleReg).HasMaxLength(32);
            entity.Property(e => e.HintCategory).HasMaxLength(40);
            entity.Property(e => e.MatchWarning).HasMaxLength(500);
            entity.Property(e => e.ExclusionReason).HasMaxLength(500);
            entity.Property(e => e.AppliedSummary).HasMaxLength(500);
            entity.Property(e => e.Notes).HasMaxLength(500);

            entity.HasIndex(e => new { e.BankAccountId, e.FingerprintHash }).IsUnique();
            entity.HasIndex(e => new { e.BankAccountId, e.TransactionDate, e.MatchStatus });
            entity.HasIndex(e => new { e.BankAccountId, e.NormalizedReference }); // Non-unique: supports 1-to-Many

            entity.HasOne(e => e.Import)
                  .WithMany(i => i.Lines)
                  .HasForeignKey(e => e.ImportId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.MatchedDriver)
                  .WithMany()
                  .HasForeignKey(e => e.MatchedDriverId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.MatchedVehicle)
                  .WithMany()
                  .HasForeignKey(e => e.MatchedVehicleId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.LinkedPayment)
                  .WithMany()
                  .HasForeignKey(e => e.LinkedPaymentId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.LinkedExpense)
                  .WithMany()
                  .HasForeignKey(e => e.LinkedExpenseId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.LinkedMaintenanceRecord)
                  .WithMany()
                  .HasForeignKey(e => e.LinkedMaintenanceRecordId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.LinkedJournalEntry)
                  .WithMany()
                  .HasForeignKey(e => e.LinkedJournalEntryId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Expense>(entity =>
        {
            entity.Property(e => e.BankReference).HasMaxLength(120);
            entity.Property(e => e.NormalizedBankReference).HasMaxLength(120);
            entity.HasIndex(e => e.NormalizedBankReference); // Non-unique: supports 1-to-Many
            entity.HasIndex(e => e.LinkedBankStatementLineId);
        });

        modelBuilder.Entity<MaintenanceRecord>(entity =>
        {
            entity.Property(e => e.BankReference).HasMaxLength(120);
            entity.Property(e => e.NormalizedBankReference).HasMaxLength(120);
            entity.HasIndex(e => e.NormalizedBankReference); // Non-unique: supports 1-to-Many
            entity.HasIndex(e => e.LinkedBankStatementLineId);
        });

        modelBuilder.Entity<MonthlyBankReconciliation>(entity =>
        {
            entity.ToTable("monthly_bank_reconciliations");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.BankAccountName).HasMaxLength(120).IsRequired();
            entity.Property(e => e.StatementOpeningBalanceKes).HasPrecision(18, 2);
            entity.Property(e => e.TotalMatchedCreditsKes).HasPrecision(18, 2);
            entity.Property(e => e.TotalMatchedDebitsKes).HasPrecision(18, 2);
            entity.Property(e => e.ExpectedClosingBalanceKes).HasPrecision(18, 2);
            entity.Property(e => e.StatementClosingBalanceKes).HasPrecision(18, 2);
            entity.Property(e => e.DifferenceKes).HasPrecision(18, 2);
            entity.Property(e => e.ConfirmedByUserId).HasMaxLength(100);
            entity.Property(e => e.ConfirmedByUserName).HasMaxLength(120);
            entity.Property(e => e.Notes).HasMaxLength(500);
            entity.HasIndex(e => new { e.BankAccountId, e.Year, e.Month }).IsUnique();
        });
    }
}
