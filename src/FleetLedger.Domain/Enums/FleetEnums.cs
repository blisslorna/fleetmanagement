namespace FleetLedger.Domain.Enums;

public enum VehicleStatus
{
    Active = 1,
    Inactive = 2,
    UnderMaintenance = 3,
    Sold = 4,
    Suspended = 5,
    Decommissioned = 6,
    Impounded = 7
}

public enum Prepayment2120HandlingMode
{
    None = 0,
    ApplyToArrears = 1,
    TransferToNewVehicle = 2,
    RefundToDriver = 3
}

public enum DriverStatus
{
    Active = 1,
    Inactive = 2,
    Suspended = 3,
    Left = 4
}

public enum AssignmentStatus
{
    Active = 1,
    Ended = 2,
    Cancelled = 3
}

public enum BankTransactionType
{
    Deposit = 1,
    Withdrawal = 2,
    Transfer = 3,
    BankCharge = 4,
    Charge = BankCharge,
    Reversal = 5,
    Other = 6
}

public enum BankTransactionStatus
{
    Imported = 1,
    MatchedPendingConfirmation = 2,
    NeedsReview = 3,
    Unmatched = 4,
    Confirmed = 5,
    Ignored = 6,
    Reversed = 7,

    /// <summary>
    /// Auto-reconciled: payment created and daily remittance allocated automatically,
    /// no owner confirmation required.
    /// </summary>
    AutoReconciled = 8,
    ManuallyReconciled = 9,

    // Backward-compatible aliases
    Matched = MatchedPendingConfirmation,
    PendingReview = NeedsReview,
    Allocated = AutoReconciled
}

public enum TransactionDirection
{
    Credit = 1,
    Debit = 2
}

public enum PaymentSourceType
{
    BankStatement = 1,
    MpesaC2B = 2,
    CounterDeposit = 3,
    DirectCash = 4,
    Adjustment = 5
}

public enum ParseConfidence
{
    Valid = 1,
    PartiallyParsed = 2,
    Invalid = 3
}

public enum ReconciliationReviewReason
{
    None = 0,
    MultipleDriverCandidates = 1,
    DriverFoundVehicleUnresolved = 2,
    PartialSmsParse = 3,
    MissingDepositorName = 4,
    MissingReference = 5,
    PossibleDuplicate = 6,
    InvalidAmount = 7,
    ReversalDetected = 8,
    ManualCorrectionRequired = 9,
    AllocationFailed = 10,
    UnknownDriver = 11,
    AssignmentMismatch = 12,
    RemittanceUnavailable = 13,
    ParseError = 14
}

public enum PaymentResolutionStatus
{
    Matched = 1,
    DriverMatchedVehicleUnresolved = 2,
    Ambiguous = 3,
    Unmatched = 4,
    ManuallyAssigned = 5
}

public enum PaymentMatchingMethod
{
    ExactName = 1,
    NormalizedName = 2,
    Alias = 3,
    ManualAssignment = 4,
    ReviewedMatch = 5,
    CashDirect = 6,
    /// <summary>Exact match against a DriverPaymentNames alias — auto-reconciliation eligible.</summary>
    ExactAlias = 8,
    /// <summary>Token-overlap fuzzy match — auto-reconciliation eligible when unambiguous.</summary>
    FuzzyAlias = 9,
    /// <summary>Auto-matched from M-Pesa C2B integration.</summary>
    MpesaC2BAuto = 10
}

public enum MatchConfidence
{
    None = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Manual = 4
}

public enum PaymentStatus
{
    Confirmed = 1,
    PendingReview = 2,
    Reversed = 3
}

public enum DailyRemittanceStatus
{
    Pending = 1,
    FullyPaid = 2,
    Underpaid = 3,
    Overpaid = 4,
    Exempted = 5,
    PendingHolidayDecision = 6
}

public enum DailyRemittanceDayStatus
{
    Open = 1,
    Closed = 2
}

public enum PaymentAllocationStatus
{
    Active = 1,
    Reversed = 2
}

public enum ExpenseStatus
{
    Active = 1,
    Voided = 2
}

public enum ExpenseScope
{
    Vehicle = 1,
    FleetGeneral = 2
}

public enum ExpenseCategory
{
    Fuel = 1,
    Repairs = 2,
    Maintenance = 3,
    Tyres = 4,
    Insurance = 5,
    Inspection = 6,
    Licence = 7,
    Parking = 8,
    Cleaning = 9,
    SpareParts = 10,
    SaccoFee = 11,
    LoanAmortization = 12,
    AdminOverhead = 13,
    Other = 14,
    PoliceBribe = 15,
    ImpoundRelease = 16,
    DriverAllowance = 17,
    CarWash = 18,
    // General / Fleet-Wide Business Overhead Categories
    SaccoLeviesAndFees = 19,
    PermitsAndLicenses = 20,
    RentAndUtilities = 21,
    AdminAndDispatchPayroll = 22,
    BankAndMobileMoneyFees = 23,
    OfficeAndSharedSupplies = 24,
    ProfessionalAndLegal = 25
}

public enum MaintenanceType
{
    EngineService = 1,
    OilChange = 2,
    BrakeService = 3,
    Tyres = 4,
    Electrical = 5,
    BodyWork = 6,
    Suspension = 7,
    Other = 8
}

public enum DocumentType
{
    Insurance = 1,
    Inspection = 2,
    RoadLicence = 3,
    SaccoPermit = 4,
    SpeedGovernor = 5,
    Other = 6
}

public enum NotificationSeverity
{
    Info = 1,
    Warning = 2,
    Danger = 3,
    Success = 4
}

public enum NotificationType
{
    DocumentExpiry = 1,
    OutstandingRemittance = 2,
    MaintenanceDue = 3,
    UnmatchedTransaction = 4,
    System = 5,
    PaymentAlert = 6,
    PublicHolidayDecision = 7
}

public enum ImportSourceType
{
    Csv = 1,
    Manual = 2,
    Sms = 3,
    Api = 4
}

public enum ImportBatchStatus
{
    Processing = 1,
    Completed = 2,
    PartialFailed = 3,
    Failed = 4
}

public enum ReviewType
{
    AutoMatched = 1,
    ConfirmedMatch = 2,
    ReassignedDriver = 3,
    Rejected = 4,
    Reversed = 5
}

public enum MaintenanceStatus
{
    Scheduled = 1,
    InProgress = 2,
    Completed = 3,
    Cancelled = 4
}

public enum DriverReliabilityTier
{
    Reliable = 1,
    Fair = 2,
    HighRisk = 3
}

public enum ReportExportFormat
{
    Excel = 1,
    Csv = 2,
    HtmlPrintable = 3
}

public enum BackupType
{
    FullManual = 1,
    FullAutomatedStartup = 2,
    FullAutomatedShutdown = 3,
    PreRestoreSnapshot = 4
}

public enum BackupStatus
{
    Success = 1,
    Failed = 2,
    Corrupted = 3,
    Restored = 4
}

public enum DiagnosticStatus
{
    Healthy = 1,
    Warning = 2,
    Critical = 3
}

public enum AutoBackupSchedule
{
    Disabled = 0,
    DailyOnStartup = 1,
    DailyOnExit = 2,
    Every12Hours = 3
}

public enum ShiftType
{
    FullDay = 1,
    Morning = 2,
    Afternoon = 3,
    Evening = 4,
    Night = 5,
    HalfDay = 6,
    QuarterDay = 7,
    DayOff = 8,
    Custom = 9
}

public enum ScheduleStatus
{
    Scheduled = 1,
    Completed = 2,
    Cancelled = 3,
    DayOff = 4,
    VehicleOffRoad = 5,
    PartialShift = 6
}

public enum ShiftImpactMode
{
    NoShiftImpact = 0,
    FullShiftExempt = 1,
    PartialShiftReducedTarget = 2
}

public enum ReversalEntityType
{
    PaymentAllocation = 1,
    Payment = 2,
    BankTransaction = 3,
    Expense = 4,
    SupplierRefund = 5
}

public enum ReversalActionType
{
    Reversal = 1,
    Cancellation = 2,
    Correction = 3,
    Restoration = 4
}

public enum ReversalReasonCategory
{
    EnteredInError = 1,
    DuplicateRecord = 2,
    IncorrectAmount = 3,
    IncorrectVehicle = 4,
    IncorrectDriver = 5,
    IncorrectDate = 6,
    BankReversalOrRecall = 7,
    SupplierRefund = 8,
    CancelledOperation = 9,
    Other = 10
}

public enum FinancialReversalStatus
{
    Pending = 1,
    Completed = 2,
    Failed = 3
}

public enum DriverType
{
    PSV = 1,
    Private = 2,
    Chauffeur = 3
}

public enum DriverIncidentCategory
{
    TrafficOffense = 1,
    RecklessDriving = 2,
    LateRemittance = 3,
    UnauthorizedRoute = 4,
    CustomerComplaint = 5,
    VehicleNeglect = 6,
    Absenteeism = 7,
    Other = 8
}

public enum DriverIncidentSeverity
{
    Minor = 1,
    Moderate = 2,
    Severe = 3,
    Critical = 4
}

public enum DriverIncidentAction
{
    Warning = 1,
    Suspension = 2,
    FineDeduction = 3,
    Retraining = 4,
    Cleared = 5
}

public enum HolidayDecisionStatus
{
    Pending = 1,
    Exempted = 2,
    Enforced = 3,
    Reduced = 4,
    PerDriver = 5
}

public enum HolidayWorkOutcome
{
    NotApplicable = 0,
    Pending = 1,
    HolidayOff = 2,
    Worked = 3,
    PartialShift = 4,
    ReliefWorked = 5
}

public enum HolidayUnansweredFallbackMode
{
    AutoExempt = 1,
    HoldPending = 2
}


