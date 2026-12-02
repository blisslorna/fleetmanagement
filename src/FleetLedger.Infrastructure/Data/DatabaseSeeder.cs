using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Infrastructure.Data;

/// <summary>
/// Idempotent reference-data and development sample-data seeder.
/// Strictly separated from EF Core schema migrations and contains zero DDL.
/// </summary>
public static class DatabaseSeeder
{
    public static async Task SeedReferenceDataAsync(FleetLedgerDbContext context)
    {
        var now = DateTime.UtcNow;

        var defaultLookups = new List<FleetLookupItem>
        {
            // 1. Driver Document Types
            new() { Category = "DriverDocumentType", Code = "DrivingLicense", DisplayName = "Driving License (DL)", Description = "Valid commercial or standard NTSA driving license", MetadataJson = "{\"requiresExpiry\":true,\"leadDays\":30,\"isMandatory\":true}", SortOrder = 1, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "DriverDocumentType", Code = "PsvBadge", DisplayName = "NTSA PSV Badge", Description = "Public Service Vehicle driver badge", MetadataJson = "{\"requiresExpiry\":true,\"leadDays\":30,\"isMandatory\":true}", SortOrder = 2, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "DriverDocumentType", Code = "GoodConduct", DisplayName = "Police Clearance / Good Conduct", Description = "DCI Police Clearance Certificate", MetadataJson = "{\"requiresExpiry\":true,\"leadDays\":45,\"isMandatory\":false}", SortOrder = 3, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "DriverDocumentType", Code = "MedicalCert", DisplayName = "Medical Fitness Certificate", Description = "Occupational health & eye test certification", MetadataJson = "{\"requiresExpiry\":true,\"leadDays\":30,\"isMandatory\":false}", SortOrder = 4, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "DriverDocumentType", Code = "NationalIdCopy", DisplayName = "National ID Copy", Description = "Government issued national identification", MetadataJson = "{\"requiresExpiry\":false,\"leadDays\":0,\"isMandatory\":true}", SortOrder = 5, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "DriverDocumentType", Code = "ContractAgreement", DisplayName = "Driver Employment Contract", Description = "Signed employment or vehicle lease agreement", MetadataJson = "{\"requiresExpiry\":false,\"leadDays\":0,\"isMandatory\":false}", SortOrder = 6, IsActive = true, IsSystemDefault = true, CreatedAt = now },

            // 2. Vehicle Document Types
            new() { Category = "VehicleDocumentType", Code = "Insurance", DisplayName = "Commercial PSV Insurance", Description = "Annual or monthly PSV comprehensive/third party policy", MetadataJson = "{\"requiresExpiry\":true,\"leadDays\":14,\"isMandatory\":true}", SortOrder = 1, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "VehicleDocumentType", Code = "Inspection", DisplayName = "NTSA Annual Inspection", Description = "Motor vehicle inspection sticker and certificate", MetadataJson = "{\"requiresExpiry\":true,\"leadDays\":30,\"isMandatory\":true}", SortOrder = 2, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "VehicleDocumentType", Code = "SpeedGovernor", DisplayName = "Speed Governor Certificate", Description = "Compliant speed limiter certification", MetadataJson = "{\"requiresExpiry\":true,\"leadDays\":14,\"isMandatory\":true}", SortOrder = 3, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "VehicleDocumentType", Code = "RoadLicence", DisplayName = "Road Transport Licence (RSL)", Description = "NTSA Road Service Licence", MetadataJson = "{\"requiresExpiry\":true,\"leadDays\":30,\"isMandatory\":true}", SortOrder = 4, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "VehicleDocumentType", Code = "SaccoPermit", DisplayName = "SACCO Operating Permit", Description = "Sacco membership route allocation sticker", MetadataJson = "{\"requiresExpiry\":true,\"leadDays\":30,\"isMandatory\":false}", SortOrder = 5, IsActive = true, IsSystemDefault = true, CreatedAt = now },

            // 3. Shift Types
            new() { Category = "ShiftType", Code = "FullDay", DisplayName = "Full Day", Description = "Standard full-day operation shift", MetadataJson = "{\"defaultTargetPercent\":100}", SortOrder = 1, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ShiftType", Code = "Morning", DisplayName = "Morning Shift", Description = "Peak early morning to midday operations", MetadataJson = "{\"defaultTargetPercent\":60}", SortOrder = 2, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ShiftType", Code = "Afternoon", DisplayName = "Afternoon Shift", Description = "Midday to evening peak operations", MetadataJson = "{\"defaultTargetPercent\":40}", SortOrder = 3, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ShiftType", Code = "Night", DisplayName = "Night Shift", Description = "Late night operations", MetadataJson = "{\"defaultTargetPercent\":50}", SortOrder = 4, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ShiftType", Code = "Custom", DisplayName = "Custom Shift", Description = "Special or non-standard hours shift", MetadataJson = "{\"defaultTargetPercent\":100}", SortOrder = 5, IsActive = true, IsSystemDefault = true, CreatedAt = now },

            // 4. Expense Categories
            new() { Category = "ExpenseCategory", Code = "Fuel", DisplayName = "Fuel (Diesel / Petrol)", Description = "Daily or trip vehicle refueling", MetadataJson = "{\"isDirectOperating\":true}", SortOrder = 1, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "Repairs", DisplayName = "Vehicle Repairs", Description = "Mechanical and unplanned breakdown repairs", MetadataJson = "{\"isDirectOperating\":true}", SortOrder = 2, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "Maintenance", DisplayName = "Scheduled Maintenance", Description = "Routine servicing, oil, and parts replacement", MetadataJson = "{\"isDirectOperating\":true}", SortOrder = 3, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "Tyres", DisplayName = "Tyres & Puncture Repairs", Description = "New tyres, retreading, and puncture fixes", MetadataJson = "{\"isDirectOperating\":true}", SortOrder = 4, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "Parking", DisplayName = "Stage / Parking Fees", Description = "County council parking and terminus levies", MetadataJson = "{\"isDirectOperating\":true}", SortOrder = 5, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "SaccoFee", DisplayName = "SACCO Management Fee", Description = "Monthly or daily Sacco operational dues", MetadataJson = "{\"isDirectOperating\":false}", SortOrder = 6, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "Cleaning", DisplayName = "Car Wash & Detailing", Description = "Vehicle cleaning and interior vacuuming", MetadataJson = "{\"isDirectOperating\":true}", SortOrder = 7, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "PoliceBribe", DisplayName = "Police / Compliance Incident", Description = "Traffic and road compliance incident expenses", MetadataJson = "{\"isDirectOperating\":false}", SortOrder = 8, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "ImpoundRelease", DisplayName = "Impound & Towing Fee", Description = "County or police yard vehicle release fees", MetadataJson = "{\"isDirectOperating\":false}", SortOrder = 9, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "DriverAllowance", DisplayName = "Driver / Crew Allowance", Description = "Meals, accommodation, or route allowances", MetadataJson = "{\"isDirectOperating\":true}", SortOrder = 10, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "AdminOverhead", DisplayName = "Fleet Office & Admin Overhead", Description = "Stationery, internet, airtime, and office general", MetadataJson = "{\"isDirectOperating\":false}", SortOrder = 11, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "Other", DisplayName = "Other Expenses", Description = "Miscellaneous uncategorized expense", MetadataJson = "{\"isDirectOperating\":false}", SortOrder = 12, IsActive = true, IsSystemDefault = true, CreatedAt = now },

            // 5. Maintenance & Repair Types
            new() { Category = "MaintenanceType", Code = "EngineService", DisplayName = "Engine Service & Tune-up", Description = "Engine oil, filters, spark plugs, timing belt check", MetadataJson = "{\"targetIntervalKm\":5000}", SortOrder = 1, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "MaintenanceType", Code = "OilChange", DisplayName = "Routine Oil & Filter Change", Description = "Standard engine lubricating oil replacement", MetadataJson = "{\"targetIntervalKm\":5000}", SortOrder = 2, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "MaintenanceType", Code = "BrakeService", DisplayName = "Brake System Overhaul", Description = "Brake pads, shoe relining, drums, discs, and fluid", MetadataJson = "{\"targetIntervalKm\":10000}", SortOrder = 3, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "MaintenanceType", Code = "Tyres", DisplayName = "Tyre Replacement & Alignment", Description = "New tyres, wheel balancing, and front-end alignment", MetadataJson = "{\"targetIntervalKm\":40000}", SortOrder = 4, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "MaintenanceType", Code = "Suspension", DisplayName = "Suspension & Bushings", Description = "Leaf springs, shock absorbers, ball joints, tie rods", MetadataJson = "{\"targetIntervalKm\":20000}", SortOrder = 5, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "MaintenanceType", Code = "Electrical", DisplayName = "Electrical, Alternator & Battery", Description = "Starter motor, battery, wiring, lights, horn", MetadataJson = "{\"targetIntervalKm\":0}", SortOrder = 6, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "MaintenanceType", Code = "BodyWork", DisplayName = "Bodywork & Paint Touch-up", Description = "Dent removal, spray painting, seat upholstery, rust repair", MetadataJson = "{\"targetIntervalKm\":0}", SortOrder = 7, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "MaintenanceType", Code = "Other", DisplayName = "General Repair / Other", Description = "Unclassified garage or vendor work", MetadataJson = "{\"targetIntervalKm\":0}", SortOrder = 8, IsActive = true, IsSystemDefault = true, CreatedAt = now },

            // 6. Vehicle Occurrence Types
            new() { Category = "VehicleOccurrenceType", Code = "Mechanical Breakdown", DisplayName = "Mechanical Breakdown", Description = "Unplanned mechanical failure (engine, gearbox, clutch, brakes)", MetadataJson = "{\"exemptTarget\":true,\"vehicleStatus\":\"UnderMaintenance\"}", SortOrder = 1, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "VehicleOccurrenceType", Code = "Garage Maintenance", DisplayName = "Garage Maintenance", Description = "Scheduled workshop servicing and preventive maintenance", MetadataJson = "{\"exemptTarget\":true,\"vehicleStatus\":\"UnderMaintenance\"}", SortOrder = 2, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "VehicleOccurrenceType", Code = "Inspection / Regulatory", DisplayName = "Inspection / Regulatory", Description = "NTSA annual inspection, speed governor, or statutory clearance", MetadataJson = "{\"exemptTarget\":true,\"vehicleStatus\":\"UnderMaintenance\"}", SortOrder = 3, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "VehicleOccurrenceType", Code = "Police / Impound", DisplayName = "Police / Impound", Description = "Police yard impound, traffic compliance grounding, or county detention", MetadataJson = "{\"exemptTarget\":true,\"vehicleStatus\":\"Suspended\"}", SortOrder = 4, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "VehicleOccurrenceType", Code = "Accident Repair", DisplayName = "Accident Repair", Description = "Collision bodywork, panel beating, or insurance assessment grounding", MetadataJson = "{\"exemptTarget\":true,\"vehicleStatus\":\"UnderMaintenance\"}", SortOrder = 5, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "VehicleOccurrenceType", Code = "Other Downtime", DisplayName = "Other Downtime", Description = "Other operational grounding or route suspension", MetadataJson = "{\"exemptTarget\":true,\"vehicleStatus\":\"UnderMaintenance\"}", SortOrder = 6, IsActive = true, IsSystemDefault = true, CreatedAt = now }
        };

        var existingLookupKeys = (await context.FleetLookupItems
            .AsNoTracking()
            .Select(l => new { l.Category, l.Code })
            .ToListAsync())
            .Select(x => $"{x.Category}::{x.Code}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missingLookups = defaultLookups
            .Where(l => !existingLookupKeys.Contains($"{l.Category}::{l.Code}"))
            .ToList();

        if (missingLookups.Count > 0)
        {
            context.FleetLookupItems.AddRange(missingLookups);
            await context.SaveChangesAsync();
        }

        var defaultSettings = new List<SystemSetting>
        {
            new() { SettingKey = "DefaultCurrency", SettingValue = "KES", Category = "Financial", Description = "Primary fleet operating currency" },
            new() { SettingKey = "MatchingConfidenceThreshold", SettingValue = "75", Category = "Matching", Description = "Minimum percentage score for pending review match" },
            new() { SettingKey = "DocumentExpiryWarningDays", SettingValue = "30", Category = "Alerts", Description = "Days ahead to alert on expiring documents" },
            new() { SettingKey = "DefaultBank", SettingValue = "Equity Bank", Category = "Banking", Description = "Default bank account for transaction imports" }
        };

        var existingSettingKeys = (await context.SystemSettings
            .AsNoTracking()
            .Select(s => s.SettingKey)
            .ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missingSettings = defaultSettings
            .Where(s => !existingSettingKeys.Contains(s.SettingKey))
            .ToList();

        if (missingSettings.Count > 0)
        {
            context.SystemSettings.AddRange(missingSettings);
            await context.SaveChangesAsync();
        }
    }

    public static async Task SeedDevelopmentSampleDataAsync(FleetLedgerDbContext context)
    {
        if (await context.Vehicles.AnyAsync() || await context.Owners.AnyAsync())
        {
            return;
        }

        var routeThika = new Route { RouteName = "Nairobi - Thika Superhighway", StartingPoint = "Nairobi CBD", Destination = "Thika Main Stage", Sacco = "SuperMetro SACCO", Status = "Active" };
        var routeKitengela = new Route { RouteName = "Nairobi - Kitengela Express", StartingPoint = "Nairobi CBD (Railways)", Destination = "Kitengela Town", Sacco = "Rembo Shuttle SACCO", Status = "Active" };
        var routeRongai = new Route { RouteName = "Nairobi - Rongai Fast Route", StartingPoint = "Nairobi CBD", Destination = "Ongata Rongai", Sacco = "Orokise SACCO", Status = "Active" };
        context.Routes.AddRange(routeThika, routeKitengela, routeRongai);
        await context.SaveChangesAsync();

        var veh1 = new Vehicle { RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "HiAce GL", Year = 2021, RouteId = routeThika.Id, Sacco = "SuperMetro SACCO", VehicleType = "14-Seater", Capacity = 14, CurrentMileage = 82400, ExpectedDailyRemittance = 10000m, ExpectedWeeklyRemittance = 60000m, Status = VehicleStatus.Active, PurchaseDate = new DateTime(2022, 3, 15), PurchasePrice = 3850000m };
        var veh2 = new Vehicle { RegistrationNumber = "KCB 456B", Make = "Nissan", Model = "NV350 Urvan", Year = 2020, RouteId = routeKitengela.Id, Sacco = "Rembo Shuttle SACCO", VehicleType = "14-Seater", Capacity = 14, CurrentMileage = 115000, ExpectedDailyRemittance = 9500m, ExpectedWeeklyRemittance = 57000m, Status = VehicleStatus.Active, PurchaseDate = new DateTime(2021, 6, 1), PurchasePrice = 3400000m };
        var veh3 = new Vehicle { RegistrationNumber = "KDG 789C", Make = "Toyota", Model = "HiAce Shark", Year = 2023, RouteId = routeRongai.Id, Sacco = "Orokise SACCO", VehicleType = "14-Seater", Capacity = 14, CurrentMileage = 34000, ExpectedDailyRemittance = 9000m, ExpectedWeeklyRemittance = 54000m, Status = VehicleStatus.Active, PurchaseDate = new DateTime(2023, 8, 20), PurchasePrice = 4200000m };
        var veh4 = new Vehicle { RegistrationNumber = "KDE 234D", Make = "Isuzu", Model = "NQR Bus", Year = 2019, RouteId = routeThika.Id, Sacco = "SuperMetro SACCO", VehicleType = "33-Seater", Capacity = 33, CurrentMileage = 168000, ExpectedDailyRemittance = 18000m, ExpectedWeeklyRemittance = 108000m, Status = VehicleStatus.UnderMaintenance, PurchaseDate = new DateTime(2020, 1, 10), PurchasePrice = 5200000m };
        context.Vehicles.AddRange(veh1, veh2, veh3, veh4);
        await context.SaveChangesAsync();

        var driverKamau = new Driver { FullName = "John Kamau", NationalId = "28475910", PhoneNumber = "0712345678", EmploymentStartDate = new DateTime(2024, 1, 1), Status = DriverStatus.Active, Address = "Kasarani, Nairobi" };
        var driverMwangi = new Driver { FullName = "Peter Mwangi", NationalId = "29384756", PhoneNumber = "0723456789", EmploymentStartDate = new DateTime(2024, 2, 15), Status = DriverStatus.Active, Address = "Kitengela, Kajiado" };
        var driverOtieno = new Driver { FullName = "David Otieno", NationalId = "30192837", PhoneNumber = "0734567890", EmploymentStartDate = new DateTime(2024, 3, 1), Status = DriverStatus.Active, Address = "Rongai, Kajiado" };
        context.Drivers.AddRange(driverKamau, driverMwangi, driverOtieno);
        await context.SaveChangesAsync();

        context.DriverPaymentNames.AddRange(
            new DriverPaymentName { DriverId = driverKamau.Id, RecognizedName = "JOHN KAMAU", NormalizedName = "JOHN KAMAU", IsPrimary = true },
            new DriverPaymentName { DriverId = driverKamau.Id, RecognizedName = "J KAMAU", NormalizedName = "J KAMAU", IsPrimary = false },
            new DriverPaymentName { DriverId = driverKamau.Id, RecognizedName = "KAMAU JOHN", NormalizedName = "KAMAU JOHN", IsPrimary = false },
            new DriverPaymentName { DriverId = driverMwangi.Id, RecognizedName = "PETER MWANGI", NormalizedName = "PETER MWANGI", IsPrimary = true },
            new DriverPaymentName { DriverId = driverMwangi.Id, RecognizedName = "P MWANGI", NormalizedName = "P MWANGI", IsPrimary = false },
            new DriverPaymentName { DriverId = driverOtieno.Id, RecognizedName = "DAVID OTIENO", NormalizedName = "DAVID OTIENO", IsPrimary = true },
            new DriverPaymentName { DriverId = driverOtieno.Id, RecognizedName = "OTIENO D", NormalizedName = "OTIENO D", IsPrimary = false }
        );
        await context.SaveChangesAsync();

        context.DriverVehicleAssignments.AddRange(
            new DriverVehicleAssignment { DriverId = driverKamau.Id, VehicleId = veh1.Id, StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 6, 30), Status = AssignmentStatus.Ended, Notes = "First contract driving KDA 123A" },
            new DriverVehicleAssignment { DriverId = driverKamau.Id, VehicleId = veh2.Id, StartDate = new DateTime(2026, 7, 1), EndDate = null, Status = AssignmentStatus.Active, Notes = "Current assignment driving KCB 456B" },
            new DriverVehicleAssignment { DriverId = driverMwangi.Id, VehicleId = veh1.Id, StartDate = new DateTime(2026, 7, 1), EndDate = null, Status = AssignmentStatus.Active, Notes = "Took over KDA 123A from July" },
            new DriverVehicleAssignment { DriverId = driverOtieno.Id, VehicleId = veh3.Id, StartDate = new DateTime(2026, 3, 1), EndDate = null, IsActive = true, Notes = "Operating KDG 789C Rongai route" }
        );
        await context.SaveChangesAsync();

        context.VehicleDocuments.AddRange(
            new VehicleDocument { VehicleId = veh1.Id, DocumentName = "Commercial PSV Insurance", DocumentType = DocumentType.Insurance, DocumentNumber = "INS-89321", IssueDate = new DateTime(2026, 1, 10), ExpiryDate = DateTime.UtcNow.AddDays(14) },
            new VehicleDocument { VehicleId = veh2.Id, DocumentName = "NTSA Annual Inspection", DocumentType = DocumentType.Inspection, DocumentNumber = "NTSA-2026-99", IssueDate = new DateTime(2025, 10, 1), ExpiryDate = DateTime.UtcNow.AddDays(45) },
            new VehicleDocument { VehicleId = veh3.Id, DocumentName = "Speed Governor Certificate", DocumentType = DocumentType.SpeedGovernor, DocumentNumber = "SP-4491", IssueDate = new DateTime(2026, 2, 20), ExpiryDate = DateTime.UtcNow.AddDays(6) },
            new VehicleDocument { VehicleId = veh4.Id, DocumentName = "Road Transport Licence", DocumentType = DocumentType.RoadLicence, DocumentNumber = "RTL-2201", IssueDate = new DateTime(2025, 9, 15), ExpiryDate = DateTime.UtcNow.AddDays(-2) }
        );

        var today = DateTime.UtcNow.Date;
        context.DailyRemittances.AddRange(
            new DailyRemittance { VehicleId = veh1.Id, DriverId = driverMwangi.Id, RemittanceDate = today, OriginalTarget = 10000m, ExpectedAmount = 10000m, CachedAllocatedAmount = 8500m, Status = DailyRemittanceStatus.Underpaid },
            new DailyRemittance { VehicleId = veh2.Id, DriverId = driverKamau.Id, RemittanceDate = today, OriginalTarget = 9500m, ExpectedAmount = 9500m, CachedAllocatedAmount = 9500m, Status = DailyRemittanceStatus.FullyPaid },
            new DailyRemittance { VehicleId = veh3.Id, DriverId = driverOtieno.Id, RemittanceDate = today, OriginalTarget = 9000m, ExpectedAmount = 9000m, CachedAllocatedAmount = 0m, Status = DailyRemittanceStatus.Pending }
        );

        context.BankTransactions.AddRange(
            new BankTransaction { ExternalTransactionReference = "EQ260922001", TransactionFingerprint = "fp_eq260922001_seed", TransactionDate = today, TransactionTime = new TimeSpan(8, 30, 0), Amount = 8500m, DepositorName = "PETER MWANGI", BankName = "Equity Bank", Status = BankTransactionStatus.MatchedPendingConfirmation, Direction = TransactionDirection.Credit },
            new BankTransaction { ExternalTransactionReference = "EQ260922002", TransactionFingerprint = "fp_eq260922002_seed", TransactionDate = today, TransactionTime = new TimeSpan(9, 15, 0), Amount = 9500m, DepositorName = "J KAMAU", BankName = "Equity Bank", Status = BankTransactionStatus.MatchedPendingConfirmation, Direction = TransactionDirection.Credit },
            new BankTransaction { ExternalTransactionReference = "EQ260922003", TransactionFingerprint = "fp_eq260922003_seed", TransactionDate = today, TransactionTime = new TimeSpan(11, 45, 0), Amount = 8500m, DepositorName = "J KAMU", BankName = "Equity Bank", Status = BankTransactionStatus.NeedsReview, ReviewReason = ReconciliationReviewReason.MultipleDriverCandidates, Direction = TransactionDirection.Credit },
            new BankTransaction { ExternalTransactionReference = "EQ260922004", TransactionFingerprint = "fp_eq260922004_seed", TransactionDate = today, TransactionTime = new TimeSpan(12, 10, 0), Amount = 7500m, DepositorName = "MARY WAMBUI", BankName = "Equity Bank", Status = BankTransactionStatus.Unmatched, Direction = TransactionDirection.Credit }
        );

        context.Expenses.AddRange(
            new Expense { VehicleId = veh1.Id, ExpenseScope = ExpenseScope.Vehicle, ExpenseDate = today, Category = ExpenseCategory.Fuel, Amount = 3500m, Description = "Daily Diesel Refill (Shell Thika Rd)" },
            new Expense { VehicleId = veh4.Id, ExpenseScope = ExpenseScope.Vehicle, ExpenseDate = today, Category = ExpenseCategory.Repairs, Amount = 14500m, Description = "Brake pad replacement & drum machining" },
            new Expense { VehicleId = null, ExpenseScope = ExpenseScope.FleetGeneral, ExpenseDate = today, Category = ExpenseCategory.AdminOverhead, Amount = 3000m, Description = "Fleet Office Internet & Stationery" }
        );

        await context.SaveChangesAsync();
    }
}
