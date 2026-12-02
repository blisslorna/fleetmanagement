using System;
using System.Linq;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FleetLedger.Tests;

public class HistoricalRecordsAndAssignmentTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public async Task ScenarioA_AutomaticHandover_TerminatesPreviousAssignmentPriorDay()
    {
        using var context = CreateInMemoryDbContext(nameof(ScenarioA_AutomaticHandover_TerminatesPreviousAssignmentPriorDay));
        var audit = new AuditService(context);
        var assignmentService = new DriverAssignmentService(context, audit);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDA 100A", Make = "Toyota", Model = "HiAce", Year = 2021, Status = VehicleStatus.Active };
        var driver1 = new Driver { Id = 1, FullName = "Driver One", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var driver2 = new Driver { Id = 2, FullName = "Driver Two", NationalId = "22222222", PhoneNumber = "0722222222", Status = DriverStatus.Active };

        context.Vehicles.Add(vehicle);
        context.Drivers.AddRange(driver1, driver2);

        // Assign Driver 1 from 2026-01-01
        var assign1 = await assignmentService.CreateAssignmentAsync(new CreateAssignmentDto(
            driver1.Id, vehicle.Id, new DateTime(2026, 1, 1), null, 10000m, "First driver"
        ));
        Assert.True(assign1.IsSuccess);

        // Assign Driver 2 from 2026-03-01
        var assign2 = await assignmentService.CreateAssignmentAsync(new CreateAssignmentDto(
            driver2.Id, vehicle.Id, new DateTime(2026, 3, 1), null, 12000m, "Second driver handover"
        ));
        Assert.True(assign2.IsSuccess);

        // Verify Driver 1 assignment was closed on 2026-02-28
        var d1Assign = await context.DriverVehicleAssignments.FindAsync(assign1.Value!.Id);
        Assert.NotNull(d1Assign);
        Assert.Equal(AssignmentStatus.Ended, d1Assign.Status);
        Assert.False(d1Assign.IsActive);
        Assert.Equal(new DateTime(2026, 2, 28), d1Assign.EndDate);

        // Verify Driver 2 assignment is active
        var d2Assign = await context.DriverVehicleAssignments.FindAsync(assign2.Value!.Id);
        Assert.NotNull(d2Assign);
        Assert.Equal(AssignmentStatus.Active, d2Assign.Status);
        Assert.True(d2Assign.IsActive);
        Assert.Equal(new DateTime(2026, 3, 1), d2Assign.StartDate);
    }

    [Fact]
    public async Task ScenarioB_NewStartDate_OnOrBeforeExistingStartDate_IsStrictlyRejected()
    {
        using var context = CreateInMemoryDbContext(nameof(ScenarioB_NewStartDate_OnOrBeforeExistingStartDate_IsStrictlyRejected));
        var audit = new AuditService(context);
        var assignmentService = new DriverAssignmentService(context, audit);

        var vehicle = new Vehicle { Id = 2, RegistrationNumber = "KDB 200B", Make = "Isuzu", Model = "NQR", Year = 2020, Status = VehicleStatus.Active };
        var driver1 = new Driver { Id = 10, FullName = "Driver John", NationalId = "10101010", PhoneNumber = "0710101010", Status = DriverStatus.Active };
        var driver2 = new Driver { Id = 20, FullName = "Driver Peter", NationalId = "20202020", PhoneNumber = "0720202020", Status = DriverStatus.Active };

        context.Vehicles.Add(vehicle);
        context.Drivers.AddRange(driver1, driver2);

        // Driver 1 assigned from 2026-02-01
        var assign1 = await assignmentService.CreateAssignmentAsync(new CreateAssignmentDto(
            driver1.Id, vehicle.Id, new DateTime(2026, 2, 1), null, 15000m
        ));
        Assert.True(assign1.IsSuccess);

        // Driver 2 attempted from 2026-02-01 (same day) -> reject
        var sameDayResult = await assignmentService.CreateAssignmentAsync(new CreateAssignmentDto(
            driver2.Id, vehicle.Id, new DateTime(2026, 2, 1), null, 15000m
        ));
        Assert.False(sameDayResult.IsSuccess);
        Assert.Contains("must be after the existing assignment start date", sameDayResult.ErrorMessage);

        // Driver 2 attempted from 2026-01-15 (prior date) -> reject
        var priorDateResult = await assignmentService.CreateAssignmentAsync(new CreateAssignmentDto(
            driver2.Id, vehicle.Id, new DateTime(2026, 1, 15), null, 15000m
        ));
        Assert.False(priorDateResult.IsSuccess);
        Assert.Contains("must be after the existing assignment start date", priorDateResult.ErrorMessage);
    }

    [Fact]
    public async Task ScenarioC_AssignmentEditAndCancellation_PreservesHistoricalIntegrity()
    {
        using var context = CreateInMemoryDbContext(nameof(ScenarioC_AssignmentEditAndCancellation_PreservesHistoricalIntegrity));
        var audit = new AuditService(context);
        var assignmentService = new DriverAssignmentService(context, audit);

        var vehicle = new Vehicle { Id = 3, RegistrationNumber = "KDC 300C", Make = "Nissan", Model = "Caravan", Year = 2019, Status = VehicleStatus.Active };
        var driver = new Driver { Id = 30, FullName = "Driver Alex", NationalId = "30303030", PhoneNumber = "0730303030", Status = DriverStatus.Active };

        context.Vehicles.Add(vehicle);
        context.Drivers.Add(driver);

        var assign = await assignmentService.CreateAssignmentAsync(new CreateAssignmentDto(
            driver.Id, vehicle.Id, new DateTime(2026, 1, 1), null, 8000m, "Initial"
        ));
        Assert.True(assign.IsSuccess);

        // Update assignment dates and notes; DTO DailyTarget (9500m) must not override Vehicle.ExpectedDailyRemittance (0m)
        var updateResult = await assignmentService.UpdateAssignmentAsync(new UpdateAssignmentDto(
            assign.Value!.Id,
            new DateTime(2026, 1, 1),
            new DateTime(2026, 6, 30),
            9500m,
            AssignmentStatus.Active,
            "Updated target for summer route"
        ));
        Assert.True(updateResult.IsSuccess);
        Assert.Equal(0m, updateResult.Value!.DailyTarget);
        Assert.Equal(new DateTime(2026, 6, 30), updateResult.Value.EndDate);

        // Now cancel assignment
        var cancelResult = await assignmentService.CancelAssignmentAsync(assign.Value.Id, "Cancelled due to mistaken entry", "Admin");
        Assert.True(cancelResult.IsSuccess);

        var cancelled = await context.DriverVehicleAssignments.FindAsync(assign.Value.Id);
        Assert.NotNull(cancelled);
        Assert.Equal(AssignmentStatus.Cancelled, cancelled.Status);
        Assert.False(cancelled.IsActive);
    }

    [Fact]
    public async Task ScenarioD_VehicleDecommissioning_ClosesAssignmentAndPreservesHistory()
    {
        using var context = CreateInMemoryDbContext(nameof(ScenarioD_VehicleDecommissioning_ClosesAssignmentAndPreservesHistory));
        var audit = new AuditService(context);
        var vehicleService = new VehicleService(context, audit);
        var assignmentService = new DriverAssignmentService(context, audit);

        var vehicle = new Vehicle { Id = 4, RegistrationNumber = "KDD 400D", Make = "Toyota", Model = "Coaster", Year = 2018, Status = VehicleStatus.Active };
        var driver = new Driver { Id = 40, FullName = "Driver Sarah", NationalId = "40404040", PhoneNumber = "0740404040", Status = DriverStatus.Active };

        context.Vehicles.Add(vehicle);
        context.Drivers.Add(driver);

        var assign = await assignmentService.CreateAssignmentAsync(new CreateAssignmentDto(
            driver.Id, vehicle.Id, new DateTime(2026, 1, 1), null, 12000m
        ));
        Assert.True(assign.IsSuccess);

        // Decommission vehicle effective 2026-05-15
        var decomDate = new DateTime(2026, 5, 15);
        var decomResult = await vehicleService.ChangeVehicleStatusAsync(new VehicleStatusChangeDto(
            vehicle.Id,
            VehicleStatus.Decommissioned,
            decomDate,
            "End of service lifespan - decommissioned"
        ));
        Assert.True(decomResult.IsSuccess);

        // Vehicle is now decommissioned
        var updatedVehicle = await context.Vehicles.FindAsync(vehicle.Id);
        Assert.Equal(VehicleStatus.Decommissioned, updatedVehicle!.Status);

        // Assignment ended on decomDate - 1 day (2026-05-14)
        var assignment = await context.DriverVehicleAssignments.FindAsync(assign.Value!.Id);
        Assert.Equal(AssignmentStatus.Ended, assignment!.Status);
        Assert.Equal(new DateTime(2026, 5, 14), assignment.EndDate);

        // Recommission vehicle back to Active
        var recommResult = await vehicleService.ChangeVehicleStatusAsync(new VehicleStatusChangeDto(
            vehicle.Id,
            VehicleStatus.Active,
            new DateTime(2026, 6, 1),
            "Refurbished and returned to fleet"
        ));
        Assert.True(recommResult.IsSuccess);

        // Verify previous assignment is NOT automatically restored
        var restoredAssign = await context.DriverVehicleAssignments.FindAsync(assign.Value.Id);
        Assert.Equal(AssignmentStatus.Ended, restoredAssign!.Status);

        // No active assignment on the recommissioned vehicle
        var activeAssign = await context.DriverVehicleAssignments
            .FirstOrDefaultAsync(a => a.VehicleId == vehicle.Id && a.Status == AssignmentStatus.Active);
        Assert.Null(activeAssign);
    }

    [Fact]
    public async Task ScenarioE_DriverDeactivation_TerminatesActiveAssignment()
    {
        using var context = CreateInMemoryDbContext(nameof(ScenarioE_DriverDeactivation_TerminatesActiveAssignment));
        var audit = new AuditService(context);
        var driverService = new DriverService(context, audit);
        var assignmentService = new DriverAssignmentService(context, audit);

        var vehicle = new Vehicle { Id = 5, RegistrationNumber = "KDE 500E", Make = "Mazda", Model = "Bongo", Year = 2017, Status = VehicleStatus.Active };
        var driver = new Driver { Id = 50, FullName = "Driver David", NationalId = "50505050", PhoneNumber = "0750505050", Status = DriverStatus.Active };

        context.Vehicles.Add(vehicle);
        context.Drivers.Add(driver);

        var assign = await assignmentService.CreateAssignmentAsync(new CreateAssignmentDto(
            driver.Id, vehicle.Id, new DateTime(2026, 1, 1), null, 7000m
        ));
        Assert.True(assign.IsSuccess);

        // Deactivate driver effective 2026-04-10
        var deactDate = new DateTime(2026, 4, 10);
        var statusResult = await driverService.ChangeDriverStatusAsync(new ChangeDriverStatusDto(
            driver.Id,
            DriverStatus.Inactive,
            deactDate,
            "Driver took personal leave"
        ));
        Assert.True(statusResult.IsSuccess);

        var updatedDriver = await context.Drivers.FindAsync(driver.Id);
        Assert.Equal(DriverStatus.Inactive, updatedDriver!.Status);

        var assignment = await context.DriverVehicleAssignments.FindAsync(assign.Value!.Id);
        Assert.Equal(AssignmentStatus.Ended, assignment!.Status);
        Assert.Equal(new DateTime(2026, 4, 9), assignment.EndDate);
    }

    [Fact]
    public async Task ScenarioF_HardDeletePrevention_BlocksDeletionWhenHistoryExists()
    {
        using var context = CreateInMemoryDbContext(nameof(ScenarioF_HardDeletePrevention_BlocksDeletionWhenHistoryExists));
        var audit = new AuditService(context);
        var vehicleService = new VehicleService(context, audit);
        var driverService = new DriverService(context, audit);

        var vehicle = new Vehicle { Id = 6, RegistrationNumber = "KDF 600F", Make = "Toyota", Model = "Voxy", Year = 2016, Status = VehicleStatus.Active };
        var driver = new Driver { Id = 60, FullName = "Driver Grace", NationalId = "60606060", PhoneNumber = "0760606060", Status = DriverStatus.Active };

        context.Vehicles.Add(vehicle);
        context.Drivers.Add(driver);

        // Add historical remittance
        context.DailyRemittances.Add(new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = new DateTime(2026, 3, 1),
            OriginalTarget = 9000m,
            ExpectedAmount = 9000m,
            CachedAllocatedAmount = 9000m,
            Status = DailyRemittanceStatus.FullyPaid
        });
        await context.SaveChangesAsync();

        // Attempt to delete vehicle
        var delVehicleResult = await vehicleService.DeleteVehicleAsync(vehicle.Id);
        Assert.False(delVehicleResult.IsSuccess);
        Assert.Contains("cannot be hard-deleted", delVehicleResult.ErrorMessage);
        Assert.NotNull(await context.Vehicles.FindAsync(vehicle.Id));

        // Attempt to delete driver
        var delDriverResult = await driverService.DeleteDriverAsync(driver.Id);
        Assert.False(delDriverResult.IsSuccess);
        Assert.Contains("cannot be hard-deleted", delDriverResult.ErrorMessage);
        Assert.NotNull(await context.Drivers.FindAsync(driver.Id));
    }

    [Fact]
    public async Task ScenarioG_ComprehensiveDetailDto_LoadsAllTabsWithFullAttribution()
    {
        using var context = CreateInMemoryDbContext(nameof(ScenarioG_ComprehensiveDetailDto_LoadsAllTabsWithFullAttribution));
        var audit = new AuditService(context);
        var vehicleService = new VehicleService(context, audit);
        var driverService = new DriverService(context, audit);
        var assignmentService = new DriverAssignmentService(context, audit);

        var vehicle = new Vehicle { Id = 7, RegistrationNumber = "KDG 700G", Make = "Scania", Model = "Bus", Year = 2022, Status = VehicleStatus.Active };
        var driver = new Driver { Id = 70, FullName = "Driver Samuel", NationalId = "70707070", PhoneNumber = "0770707070", Status = DriverStatus.Active };

        context.Vehicles.Add(vehicle);
        context.Drivers.Add(driver);

        // Assignment
        await assignmentService.CreateAssignmentAsync(new CreateAssignmentDto(
            driver.Id, vehicle.Id, new DateTime(2026, 1, 1), null, 20000m
        ));

        // Expense
        context.Expenses.Add(new Expense
        {
            VehicleId = vehicle.Id,
            ExpenseDate = new DateTime(2026, 2, 1),
            Category = ExpenseCategory.Fuel,
            Amount = 5000m,
            Description = "Diesel 50L",
            FuelLitres = 50m,
            PricePerLitre = 100m,
            PaymentMethod = "M-Pesa"
        });

        // Maintenance
        context.MaintenanceRecords.Add(new MaintenanceRecord
        {
            VehicleId = vehicle.Id,
            ServiceDate = new DateTime(2026, 2, 10),
            MaintenanceType = MaintenanceType.OilChange,
            Mileage = 50000,
            Cost = 8000m,
            Garage = "Quick Lube",
            Status = MaintenanceStatus.Completed
        });

        // Document
        context.VehicleDocuments.Add(new VehicleDocument
        {
            VehicleId = vehicle.Id,
            DocumentType = DocumentType.Insurance,
            DocumentNumber = "INS-9999",
            IssueDate = new DateTime(2026, 1, 1),
            ExpiryDate = new DateTime(2027, 1, 1)
        });

        // Driver Compliance
        context.DriverComplianceRecords.Add(new DriverComplianceRecord
        {
            DriverId = driver.Id,
            DocumentType = "National Driving License",
            ReferenceNumber = "DL-TEST-9999",
            Status = "Active",
            CreatedAt = DateTime.UtcNow
        });

        // Payment Attribution
        var bankTx = new BankTransaction
        {
            DepositorName = "SAMUEL K. DRIVER",
            ExternalTransactionReference = "MPESA12345",
            Amount = 20000m,
            TransactionDate = new DateTime(2026, 2, 1)
        };
        context.BankTransactions.Add(bankTx);
        await context.SaveChangesAsync();

        context.Payments.Add(new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            BankTransactionId = bankTx.Id,
            Amount = 20000m,
            PaymentDate = new DateTime(2026, 2, 1),
            Status = PaymentStatus.Confirmed
        });

        // Daily Remittance
        context.DailyRemittances.Add(new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = new DateTime(2026, 2, 1),
            ExpectedAmount = 20000m,
            CachedAllocatedAmount = 20000m,
            Status = DailyRemittanceStatus.FullyPaid
        });

        await context.SaveChangesAsync();

        // 1. Check Vehicle Comprehensive Detail (7 sections)
        var vDetail = await vehicleService.GetVehicleComprehensiveDetailAsync(vehicle.Id);
        Assert.NotNull(vDetail);
        Assert.Equal("KDG 700G", vDetail.Overview.RegistrationNumber);
        Assert.Single(vDetail.CurrentAssignments);
        Assert.Single(vDetail.Expenses);
        Assert.Equal(5000m, vDetail.Expenses[0].Amount);
        Assert.Single(vDetail.Maintenance);
        Assert.Equal(8000m, vDetail.Maintenance[0].Cost);
        Assert.Single(vDetail.Documents);
        Assert.Equal("INS-9999", vDetail.Documents[0].DocumentNumber);
        Assert.Single(vDetail.Remittances);

        // 2. Check Driver Comprehensive Detail (6 sections)
        var dDetail = await driverService.GetDriverComprehensiveDetailAsync(driver.Id);
        Assert.NotNull(dDetail);
        Assert.Equal("Driver Samuel", dDetail.Overview.FullName);
        Assert.Single(dDetail.VehicleHistory);
        Assert.Single(dDetail.Remittances);
        Assert.Equal("SAMUEL K. DRIVER", dDetail.Remittances[0].DepositorName);
        Assert.Equal("MPESA12345", dDetail.Remittances[0].ReferenceNumber);
        Assert.Equal("KDG 700G", dDetail.Remittances[0].VehicleRegistration);
        Assert.NotEmpty(dDetail.Compliance);
    }
}
