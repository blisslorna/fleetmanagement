using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Backup;

public partial class BackupService(
    FleetLedgerDbContext dbContext,
    IAppLogger logger,
    IAuditService auditService) : IBackupService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAppLogger _logger = logger;
    private readonly IAuditService _auditService = auditService;
    private readonly MySqlMetadataDumper _metadataDumper = new(dbContext);
    private readonly MySqlNativeDumper _nativeDumper = new(logger);
    private readonly BackupRetentionService _retentionService = new(logger, auditService);
    private readonly RestoreValidationService _validationService = new(dbContext);

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InProcessRestoreLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim JournalWriteLock = new(1, 1);

    public string GetDefaultBackupDirectory()
    {
        // 1. Prioritize explicit environment variable (e.g. set in container or systemd)
        string? envDir = Environment.GetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            if (!Directory.Exists(envDir))
            {
                Directory.CreateDirectory(envDir);
            }
            return envDir;
        }

        // 2. Production server default outside application deployment folder
        string dir;
        if (!OperatingSystem.IsWindows())
        {
            // Linux / Unix server standard backup path, with fallback if permissions restricted
            try
            {
                dir = "/var/backups/fleetledger";
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                return dir;
            }
            catch
            {
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FleetLedger", "Backups");
            }
        }
        else
        {
            // Windows server common data or local app data
            string commonData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (!string.IsNullOrWhiteSpace(commonData))
            {
                dir = Path.Combine(commonData, "FleetLedger", "Backups");
            }
            else
            {
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FleetLedger", "Backups");
            }
        }

        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }
        return dir;
    }

    public async Task<BackupMetadataDto> CreateBackupAsync(CreateBackupRequestDto request)
    {
        string backupDir = string.IsNullOrWhiteSpace(request.BackupDirectory)
            ? GetDefaultBackupDirectory()
            : request.BackupDirectory;

        if (!Directory.Exists(backupDir))
        {
            Directory.CreateDirectory(backupDir);
        }

        string prefix = request.BackupType switch
        {
            BackupType.PreRestoreSnapshot => "pre_restore_snapshot",
            BackupType.FullAutomatedStartup => "startup_backup",
            BackupType.FullAutomatedShutdown => "shutdown_backup",
            _ => "fleetledger_backup"
        };

        string fileName = !string.IsNullOrWhiteSpace(request.CustomFileName)
            ? (request.CustomFileName.EndsWith(".flb", StringComparison.OrdinalIgnoreCase) ? request.CustomFileName : request.CustomFileName + ".flb")
            : $"{prefix}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.flb";

        string targetFilePath = Path.Combine(backupDir, fileName);
        if (string.IsNullOrWhiteSpace(request.CustomFileName) && File.Exists(targetFilePath))
        {
            fileName = $"{prefix}_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.flb";
            targetFilePath = Path.Combine(backupDir, fileName);
        }

        _logger.LogInfo($"Starting database backup: {fileName} (Type: {request.BackupType})", "Backup", "CreateBackup", request.CreatedBy);

        // 1. Dump database schema and data
        string? sqlScript = null;
        int tableCount;

        // Try native mysqldump if relational MySQL
        if (_dbContext.Database.IsRelational() && _dbContext.Database.IsMySql())
        {
            var conn = _dbContext.Database.GetDbConnection();
            var csb = new MySqlConnector.MySqlConnectionStringBuilder(conn.ConnectionString);
            sqlScript = await _nativeDumper.TryDumpAsync(csb.Server, (int)csb.Port, csb.Database, csb.UserID, csb.Password);
        }

        if (string.IsNullOrWhiteSpace(sqlScript))
        {
            (sqlScript, tableCount) = await _metadataDumper.DumpDatabaseAsync();
        }
        else
        {
            tableCount = RequiredSchemaDefinition.Current.RequiredTables.Count;
        }

        string dbName = "fleetledgerdb";
        try
        {
            if (_dbContext.Database.IsRelational())
            {
                dbName = _dbContext.Database.GetDbConnection().Database ?? "fleetledgerdb";
            }
        }
        catch
        {
            dbName = "fleetledgerdb";
        }

        // 2. Prepare manifest
        var manifest = new BackupManifest
        {
            ApplicationVersion = AppVersionInfo.Version,
            BuildNumber = AppVersionInfo.BuildNumber,
            SchemaVersion = AppVersionInfo.ApplicationSchemaVersion,
            CreatedAtUtc = DateTime.UtcNow,
            CreatedBy = request.CreatedBy,
            DatabaseName = dbName,
            BackupType = request.BackupType,
            DatabaseEngine = "MySQL",
            TableCount = tableCount,
            PayloadSha256 = BackupIntegrityService.ComputeSha256Hex(System.Text.Encoding.UTF8.GetBytes(sqlScript))
        };

        // 3. Pack payload (manifest + SQL script)
        byte[] payloadBytes = BackupIntegrityService.PackPayload(manifest, sqlScript);
        byte[] checksum = BackupIntegrityService.ComputeSha256(payloadBytes);
        ulong originalLength = (ulong)payloadBytes.Length;

        // 4. Compress with GZip
        byte[] compressedBytes = BackupEncryptionService.Compress(payloadBytes);

        // 5. Encrypt if password provided
        var header = new FlbHeader
        {
            Version = FlbHeader.CurrentVersion,
            OriginalLength = originalLength,
            Checksum = checksum
        };

        byte[] finalPayload;

        if (!string.IsNullOrWhiteSpace(request.EncryptionPassword))
        {
            header.AlgorithmId = FlbHeader.AlgoAes256Gcm;
            header.KdfId = FlbHeader.KdfPbkdf2Sha256;
            header.IterationCount = BackupEncryptionService.DefaultIterationCount;

            var (cipherText, nonce, tag, salt, iterations) = BackupEncryptionService.Encrypt(
                compressedBytes,
                request.EncryptionPassword,
                BackupEncryptionService.DefaultIterationCount);

            header.Salt = salt;
            header.Nonce = nonce;
            header.Tag = tag;
            header.IterationCount = iterations;
            finalPayload = cipherText;
        }
        else
        {
            header.AlgorithmId = FlbHeader.AlgoNone;
            header.KdfId = FlbHeader.KdfNone;
            finalPayload = compressedBytes;
        }

        // 6. Write container file
        try
        {
            using (var fs = new FileStream(targetFilePath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                FlbContainerWriter.WriteContainer(fs, header, finalPayload);
                fs.Flush(flushToDisk: true);
            }
        }
        catch
        {
            TryDeletePartialArchive(targetFilePath);
            throw;
        }

        var fileInfo = new FileInfo(targetFilePath);
        fileInfo.Refresh();
        if (!fileInfo.Exists || fileInfo.Length <= 0)
        {
            TryDeletePartialArchive(targetFilePath);
            throw new IOException($"Backup archive '{fileName}' could not be verified on disk (missing or empty). Retention pruning was not performed.");
        }

        bool isSafetySnapshot = request.BackupType == BackupType.PreRestoreSnapshot;
        var metadata = new BackupMetadataDto
        {
            FileName = fileName,
            FullPath = targetFilePath,
            RelativePath = fileName,
            FileSizeBytes = fileInfo.Length,
            FormattedSize = FormatBytes(fileInfo.Length),
            CreatedAtUtc = manifest.CreatedAtUtc,
            CreatedAtEat = ToEat(manifest.CreatedAtUtc),
            BackupType = manifest.BackupType,
            SnapshotCategory = ClassifySnapshotCategory(manifest.BackupType, fileName),
            IsEncrypted = header.AlgorithmId != FlbHeader.AlgoNone,
            IsSafetySnapshot = isSafetySnapshot,
            IsPinned = false,
            IsProtected = isSafetySnapshot,
            FileExists = fileInfo.Exists,
            SchemaVersion = manifest.SchemaVersion,
            TableCount = manifest.TableCount,
            ChecksumSha256 = Convert.ToHexString(checksum),
            ApplicationVersion = manifest.ApplicationVersion
        };

        await _auditService.LogAsync(
            "BackupCreated",
            "Backup",
            fileName,
            null,
            metadata.FormattedSize,
            $"Database backup created successfully ({metadata.FormattedSize}, Encrypted: {metadata.IsEncrypted}).",
            request.CreatedBy);

        _logger.LogInfo($"Backup created successfully: {targetFilePath} ({metadata.FormattedSize})", "Backup", "CreateBackup", request.CreatedBy);
        return metadata;
    }

    public Task<RestoreResultDto> RestoreBackupAsync(RestoreBackupRequestDto request)
        => ExecuteRestoreCoreAsync(request, isRollback: false);

    public Task<RestoreResultDto> RollbackFromSafetySnapshotAsync(
        string safetySnapshotPath,
        string restoredBy = "Owner",
        string? password = null)
    {
        return ExecuteRestoreCoreAsync(new RestoreBackupRequestDto
        {
            BackupFilePath = safetySnapshotPath,
            DecryptionPassword = password,
            CreateSafetySnapshot = false,
            RestoredBy = restoredBy
        }, isRollback: true);
    }

    private async Task<RestoreResultDto> ExecuteRestoreCoreAsync(RestoreBackupRequestDto request, bool isRollback)
    {
        var sw = Stopwatch.StartNew();
        string operationName = isRollback ? "Rollback" : "Restore";

        if (!File.Exists(request.BackupFilePath))
        {
            throw new FileNotFoundException($"The specified backup file was not found: {request.BackupFilePath}");
        }

        string destinationDb = _dbContext.Database.IsRelational()
            ? (_dbContext.Database.GetDbConnection().Database ?? "relational")
            : $"in_memory:{_dbContext.ContextId.InstanceId}";

        var localGate = InProcessRestoreLocks.GetOrAdd(destinationDb, _ => new SemaphoreSlim(1, 1));
        if (!await localGate.WaitAsync(0))
        {
            throw new InvalidOperationException($"Another {operationName.ToLowerInvariant()} operation is already in progress for database '{destinationDb}'.");
        }

        DbConnection? pinnedConn = null;
        bool openedHere = false;
        string? mysqlLockName = null;
        bool mysqlLockAcquired = false;
        string? safetySnapshotPath = null;
        bool startJournalPersisted = false;
        string restoreOperationId = Guid.NewGuid().ToString("N");

        try
        {
            if (_dbContext.Database.IsRelational() && _dbContext.Database.IsMySql())
            {
                pinnedConn = _dbContext.Database.GetDbConnection();
                openedHere = pinnedConn.State != ConnectionState.Open;
                if (openedHere)
                {
                    await pinnedConn.OpenAsync();
                }

                destinationDb = pinnedConn.Database;
                mysqlLockName = BuildAdvisoryLockName(destinationDb);

                await using var lockCmd = pinnedConn.CreateCommand();
                lockCmd.CommandText = "SELECT GET_LOCK(@lockName, 0);";
                var pLock = lockCmd.CreateParameter();
                pLock.ParameterName = "@lockName";
                pLock.Value = mysqlLockName;
                lockCmd.Parameters.Add(pLock);

                var lockResult = await lockCmd.ExecuteScalarAsync();
                if (lockResult == null || lockResult == DBNull.Value || Convert.ToInt32(lockResult) != 1)
                {
                    throw new InvalidOperationException(
                        $"Another {operationName.ToLowerInvariant()} operation holds the database advisory lock for '{destinationDb}'.");
                }
                mysqlLockAcquired = true;
            }

            // Durable external journal entry BEFORE any mutation
            await AppendRestoreJournalAsync(isRollback ? "RollbackStarted" : "RestoreStarted", destinationDb, request.BackupFilePath, null, request.RestoredBy, "Initiating validated restore pipeline.", restoreOperationId);
            startJournalPersisted = true;
            _logger.LogInfo($"Initiating {operationName.ToLowerInvariant()} from archive: {request.BackupFilePath} into '{destinationDb}'", "Backup", operationName, request.RestoredBy);

            // 1. Read and validate container
            FlbHeader header;
            byte[] rawPayload;
            using (var fs = new FileStream(request.BackupFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                (header, rawPayload) = FlbContainerReader.ReadContainer(fs);
            }

            // 2. Decrypt if encrypted
            byte[] compressedBytes;
            if (header.AlgorithmId == FlbHeader.AlgoAes256Gcm)
            {
                if (string.IsNullOrEmpty(request.DecryptionPassword))
                {
                    throw new InvalidOperationException("This backup is encrypted with AES-256-GCM. A decryption password is required.");
                }

                compressedBytes = BackupEncryptionService.Decrypt(
                    rawPayload,
                    request.DecryptionPassword,
                    header.Salt,
                    header.Nonce,
                    header.Tag,
                    (int)header.IterationCount);
            }
            else
            {
                compressedBytes = rawPayload;
            }

            // 3. Decompress & verify SHA-256
            byte[] payloadBytes = BackupEncryptionService.Decompress(compressedBytes);
            if (!BackupIntegrityService.VerifyChecksum(payloadBytes, header.Checksum))
            {
                throw new CorruptedBackupException("Backup payload SHA-256 integrity verification failed. The archive may be corrupted.");
            }

            // 4. Unpack manifest and SQL
            var (manifest, sqlScript) = BackupIntegrityService.UnpackPayload(payloadBytes);

            // 5. Schema Version Migration Protection Invariant
            if (manifest.SchemaVersion > AppVersionInfo.ApplicationSchemaVersion)
            {
                throw new InvalidOperationException(
                    $"This backup was created by a newer version of FleetLedger (Schema v{manifest.SchemaVersion}, App expects v{AppVersionInfo.ApplicationSchemaVersion}). " +
                    "Please update FleetLedger before restoring this backup.");
            }

            // 6. Syntax-Aware SQL Validation & Destination Protection BEFORE any mutation
            IReadOnlyList<string> validatedStatements = [];
            if (_dbContext.Database.IsRelational())
            {
                var sqlCheck = SqlRestoreScriptValidator.ValidateAndSplitStatements(sqlScript, destinationDb);
                if (!sqlCheck.IsValid)
                {
                    throw new InvalidOperationException($"Restore script rejected by destination protection validator: {sqlCheck.ErrorMessage}");
                }
                validatedStatements = sqlCheck.Statements;
            }

            // 7. Mandatory Verified Safety Snapshot before live database mutation
            string? snapshotPassword = null;
            if (request.CreateSafetySnapshot)
            {
                await AppendRestoreJournalAsync("SafetySnapshotStarted", destinationDb, request.BackupFilePath, null, request.RestoredBy, "Creating pre-restore safety snapshot.");
                _logger.LogInfo("Generating mandatory pre-restore safety snapshot...", "Backup", "SafetySnapshot", request.RestoredBy);

                var encSetting = await _dbContext.SystemSettings
                    .AsNoTracking()
                    .FirstOrDefaultAsync(s => s.SettingKey == "EnableBackupEncryption");
                bool encryptionEnabled = encSetting != null &&
                    bool.TryParse(encSetting.SettingValue, out bool parsedEnc) && parsedEnc;
                if (encryptionEnabled)
                {
                    if (!string.IsNullOrWhiteSpace(request.DecryptionPassword))
                    {
                        snapshotPassword = request.DecryptionPassword;
                    }
                    else
                    {
                        var storedCred = await _dbContext.SystemSettings
                            .AsNoTracking()
                            .FirstOrDefaultAsync(s => s.SettingKey == "ProtectedBackupPassword");
                        if (storedCred != null && !string.IsNullOrWhiteSpace(storedCred.SettingValue))
                        {
                            try { snapshotPassword = Security.DpapiDataProtector.Unprotect(storedCred.SettingValue); }
                            catch { snapshotPassword = null; }
                        }
                    }
                }

                var snapshotRequest = new CreateBackupRequestDto
                {
                    BackupDirectory = Path.GetDirectoryName(request.BackupFilePath),
                    BackupType = BackupType.PreRestoreSnapshot,
                    CreatedBy = request.RestoredBy,
                    EncryptionPassword = snapshotPassword,
                    CustomFileName = $"pre_restore_safety_snapshot_{DateTime.UtcNow:yyyyMMdd_HHmmss}.flb"
                };

                var snapshotMeta = await CreateBackupAsync(snapshotRequest);
                safetySnapshotPath = snapshotMeta.FullPath;

                var snapshotValidation = await VerifyBackupIntegrityAsync(safetySnapshotPath, snapshotPassword);
                if (!snapshotValidation.IsValid)
                {
                    throw new InvalidOperationException(
                        "The pre-restore safety snapshot could not be verified. Live database restoration has been safely aborted to prevent data loss.");
                }

                await AppendRestoreJournalAsync("SafetySnapshotCompleted", destinationDb, request.BackupFilePath, safetySnapshotPath, request.RestoredBy, "Pre-restore safety snapshot verified.");
                _logger.LogInfo($"Pre-restore safety snapshot verified: {safetySnapshotPath}", "Backup", "SafetySnapshot", request.RestoredBy);
            }

            // 8. Complete Replacement Execution + Version-Aware EF Core Migration
            string? mpesaPreservationArtifactPath = null;
            try
            {
                if (_dbContext.Database.IsRelational() && _dbContext.Database.IsMySql() && pinnedConn != null)
                {
                    await AssertConnectionDatabaseAsync(pinnedConn, destinationDb);

                    if (!isRollback)
                    {
                        mpesaPreservationArtifactPath = await CreateDurableMpesaPreservationArtifactAsync(
                            pinnedConn,
                            destinationDb,
                            restoreOperationId,
                            request.BackupFilePath,
                            GetDefaultBackupDirectory());
                    }

                    await AppendRestoreJournalAsync("DestinationCleanupStarted", destinationDb, request.BackupFilePath, safetySnapshotPath, request.RestoredBy, "Dropping existing destination schema objects.");
                    await DropAllDestinationSchemaObjectsAsync(pinnedConn, destinationDb);
                    await AppendRestoreJournalAsync("DestinationCleanupCompleted", destinationDb, request.BackupFilePath, safetySnapshotPath, request.RestoredBy, "Destination schema objects dropped.");

                    await AppendRestoreJournalAsync("RestoreSqlStarted", destinationDb, request.BackupFilePath, safetySnapshotPath, request.RestoredBy, $"Executing {validatedStatements.Count} validated SQL statements.");
                    await ExecuteValidatedStatementsAsync(pinnedConn, validatedStatements);
                    await AssertConnectionDatabaseAsync(pinnedConn, destinationDb);
                    await AppendRestoreJournalAsync("RestoreSqlCompleted", destinationDb, request.BackupFilePath, safetySnapshotPath, request.RestoredBy, "Validated SQL restore statements executed.");
                }

                await AppendRestoreJournalAsync("MigrationStarted", destinationDb, request.BackupFilePath, safetySnapshotPath, request.RestoredBy, "Running post-restore EF Core migrations and reference seeding.");
                if (_dbContext.Database.IsRelational())
                {
                    await _dbContext.Database.MigrateAsync();
                }

                if (!isRollback && _dbContext.Database.IsRelational() && _dbContext.Database.IsMySql() && pinnedConn != null && !string.IsNullOrEmpty(mpesaPreservationArtifactPath))
                {
                    await RestoreDurableMpesaTransactionsAsync(
                        pinnedConn,
                        destinationDb,
                        restoreOperationId,
                        mpesaPreservationArtifactPath,
                        request.BackupFilePath,
                        safetySnapshotPath,
                        request.RestoredBy);
                }

                await DatabaseSeeder.SeedReferenceDataAsync(_dbContext);
                await AppendRestoreJournalAsync("MigrationCompleted", destinationDb, request.BackupFilePath, safetySnapshotPath, request.RestoredBy, "Post-restore EF Core migrations and reference seeding completed.");
            }
            catch (Exception ex)
            {
                _logger.LogCritical(
                    $"Live database {operationName.ToLowerInvariant()} execution failed midway: {ex.Message}. Recovery is available via safety snapshot: {safetySnapshotPath}",
                    ex,
                    "Backup",
                    $"Execute{operationName}",
                    request.RestoredBy);

                throw new InvalidOperationException(
                    $"Database {operationName.ToLowerInvariant()} encountered a critical execution error: {ex.Message}. " +
                    (safetySnapshotPath != null
                        ? $"An uncorrupted safety snapshot was created prior to mutation at: '{safetySnapshotPath}'. You can restore this snapshot to recover."
                        : "No safety snapshot was recorded.") +
                    (!string.IsNullOrEmpty(mpesaPreservationArtifactPath)
                        ? $" Durable M-Pesa preservation artifact retained at: '{mpesaPreservationArtifactPath}'."
                        : string.Empty),
                    ex);
            }

            // 9. Post-Restore Read-Only Structural, Relationship & Financial Validation Phase
            await AppendRestoreJournalAsync("ValidationStarted", destinationDb, request.BackupFilePath, safetySnapshotPath, request.RestoredBy, "Running post-restore structural, relationship, and financial validation.");
            _logger.LogInfo("Running post-restore structural, relationship, and financial validation...", "Backup", "ValidateRestored", request.RestoredBy);
            var validationResult = await _validationService.ValidateRestoredDatabaseAsync(manifest.SchemaVersion);
            await AppendRestoreJournalAsync("ValidationCompleted", destinationDb, request.BackupFilePath, safetySnapshotPath, request.RestoredBy, $"Validation finished (IsValid={validationResult.IsValid}).");

            sw.Stop();

            if (!validationResult.IsValid)
            {
                await AppendRestoreJournalAsync(
                    isRollback ? "RollbackFailed" : "RestoreFailed",
                    destinationDb,
                    request.BackupFilePath,
                    safetySnapshotPath,
                    request.RestoredBy,
                    string.Join(" | ", validationResult.ValidationErrors));

                string rollbackNote = string.Empty;
                if (!isRollback && !string.IsNullOrEmpty(safetySnapshotPath) && File.Exists(safetySnapshotPath))
                {
                    try
                    {
                        var rollbackRes = await ExecuteRestoreCoreAsync(new RestoreBackupRequestDto
                        {
                            BackupFilePath = safetySnapshotPath,
                            DecryptionPassword = snapshotPassword,
                            CreateSafetySnapshot = false,
                            RestoredBy = request.RestoredBy
                        }, isRollback: true);

                        rollbackNote = rollbackRes.Success
                            ? " Automatic rollback to pre-restore safety snapshot succeeded."
                            : $" Automatic rollback attempted but failed: {rollbackRes.Message}";

                        await _auditService.LogAsync(
                            "BackupAutoRollbackAttempted",
                            "Backup",
                            Path.GetFileName(safetySnapshotPath),
                            "PostRestoreValidationFailed",
                            rollbackRes.Success ? "RollbackSucceeded" : "RollbackFailed",
                            $"Auto-rollback after failed validation of '{Path.GetFileName(request.BackupFilePath)}'.{rollbackNote}",
                            request.RestoredBy);
                    }
                    catch (Exception rbEx)
                    {
                        rollbackNote = $" Automatic rollback failed with error: {rbEx.Message}";
                        await _auditService.LogAsync(
                            "BackupAutoRollbackAttempted",
                            "Backup",
                            Path.GetFileName(safetySnapshotPath),
                            "PostRestoreValidationFailed",
                            "RollbackException",
                            $"Auto-rollback threw exception: {rbEx.Message}",
                            request.RestoredBy);
                    }
                }

                return new RestoreResultDto
                {
                    Success = false,
                    Message = $"Database {operationName.ToLowerInvariant()} failed post-restore validation: {string.Join("; ", validationResult.ValidationErrors.Take(3))}{rollbackNote}",
                    DurationMs = sw.ElapsedMilliseconds,
                    TablesRestored = manifest.TableCount,
                    SafetySnapshotPath = safetySnapshotPath,
                    SafetySnapshotFileName = safetySnapshotPath != null ? Path.GetFileName(safetySnapshotPath) : null,
                    Validation = validationResult
                };
            }

            await AppendRestoreJournalAsync(
                isRollback ? "RollbackCompleted" : "RestoreCompleted",
                destinationDb,
                request.BackupFilePath,
                safetySnapshotPath,
                request.RestoredBy,
                $"Completed and validated ({validationResult.TablesVerified} tables, {sw.ElapsedMilliseconds}ms).");

            if (!string.IsNullOrEmpty(mpesaPreservationArtifactPath) && File.Exists(mpesaPreservationArtifactPath))
            {
                try { File.Delete(mpesaPreservationArtifactPath); } catch { /* Best-effort cleanup after verified completion */ }
            }

            await _auditService.LogAsync(
                isRollback ? "DatabaseRolledBack" : "DatabaseRestored",
                "Backup",
                Path.GetFileName(request.BackupFilePath),
                safetySnapshotPath,
                manifest.ApplicationVersion,
                $"Database successfully {(isRollback ? "rolled back" : "restored")} and validated ({validationResult.TablesVerified} tables, {sw.ElapsedMilliseconds}ms).",
                request.RestoredBy);

            return new RestoreResultDto
            {
                Success = true,
                Message = isRollback
                    ? "Database rolled back from safety snapshot and validated successfully."
                    : "Database restored and validated successfully.",
                DurationMs = sw.ElapsedMilliseconds,
                TablesRestored = manifest.TableCount,
                SafetySnapshotPath = safetySnapshotPath,
                SafetySnapshotFileName = safetySnapshotPath != null ? Path.GetFileName(safetySnapshotPath) : null,
                Validation = validationResult
            };
        }
        catch (Exception ex) when (ex is not FileNotFoundException)
        {
            if (startJournalPersisted)
            {
                await AppendRestoreJournalAsync(
                    isRollback ? "RollbackFailed" : "RestoreFailed",
                    destinationDb,
                    request.BackupFilePath,
                    safetySnapshotPath,
                    request.RestoredBy,
                    ex.Message);
            }
            throw;
        }
        finally
        {
            if (mysqlLockAcquired && pinnedConn != null && !string.IsNullOrEmpty(mysqlLockName))
            {
                try
                {
                    if (pinnedConn.State == ConnectionState.Open)
                    {
                        await using var releaseCmd = pinnedConn.CreateCommand();
                        releaseCmd.CommandText = "SELECT RELEASE_LOCK(@lockName);";
                        var pRelease = releaseCmd.CreateParameter();
                        pRelease.ParameterName = "@lockName";
                        pRelease.Value = mysqlLockName;
                        releaseCmd.Parameters.Add(pRelease);
                        await releaseCmd.ExecuteScalarAsync(CancellationToken.None);
                    }
                }
                catch
                {
                    // Never return a potentially locked session back to the connection pool
                    await pinnedConn.DisposeAsync();
                }
            }

            if (openedHere && pinnedConn != null && pinnedConn.State == ConnectionState.Open)
            {
                await pinnedConn.CloseAsync();
            }

            localGate.Release();
        }
    }

    public static string BuildAdvisoryLockName(string databaseName)
    {
        var normalized = (databaseName ?? string.Empty).Trim().ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        // "fl:rst:" (7 chars) + 32 hex chars = 39 chars (strictly <= MySQL's 64-char limit)
        return "fl:rst:" + Convert.ToHexString(hash[..16]).ToLowerInvariant();
    }

    private async Task AppendRestoreJournalAsync(
        string eventType,
        string destinationDb,
        string backupPath,
        string? safetySnapshotPath,
        string performedBy,
        string message,
        string? restoreOperationId = null)
    {
        try
        {
            string journalPath = Path.Combine(GetDefaultBackupDirectory(), "restore_journal.jsonl");
            var entry = JsonSerializer.Serialize(new
            {
                timestampUtc = DateTime.UtcNow.ToString("O"),
                eventType,
                destinationDb,
                restoreOperationId,
                backupFile = Path.GetFileName(backupPath),
                safetySnapshotPath,
                performedBy,
                message
            }) + Environment.NewLine;

            await JournalWriteLock.WaitAsync();
            try
            {
                await using var fs = new FileStream(
                    journalPath,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.Read,
                    bufferSize: 4096,
                    FileOptions.WriteThrough);
                var bytes = Encoding.UTF8.GetBytes(entry);
                await fs.WriteAsync(bytes);
                await fs.FlushAsync();
            }
            finally
            {
                JournalWriteLock.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogCritical($"Failed to write external restore journal entry ({eventType}): {ex.Message}", ex, "Backup", "RestoreJournal", performedBy);
            if (IsPreMutationRequiredJournalEvent(eventType))
            {
                string op = eventType.StartsWith("Rollback", StringComparison.Ordinal) ? "rollback" : "restore";
                throw new InvalidOperationException($"Cannot proceed with {op} because external restore journal is not writable: {ex.Message}", ex);
            }
        }
    }

    private static bool IsPreMutationRequiredJournalEvent(string eventType) =>
        string.Equals(eventType, "RestoreStarted", StringComparison.Ordinal) ||
        string.Equals(eventType, "RollbackStarted", StringComparison.Ordinal);

    private sealed record MpesaPreservedCell(string Kind, string? Value);

    private sealed record MpesaPreservationPayload(
        string DatabaseName,
        string RestoreOperationId,
        DateTime CreatedAtUtc,
        string SourceBackupFile,
        string State,
        string CreateTableSql,
        List<string> Columns,
        List<Dictionary<string, MpesaPreservedCell>> Rows);

    private sealed record MpesaPreservationArtifact(
        MpesaPreservationPayload Payload,
        string PayloadSha256);

    public async Task<int> RecoverPreservedMpesaFromArtifactAsync(
        string preservationArtifactPath,
        string expectedRestoreOperationId,
        string recoveredBy = "Owner")
    {
        if (string.IsNullOrWhiteSpace(preservationArtifactPath) || !File.Exists(preservationArtifactPath))
        {
            throw new FileNotFoundException($"M-Pesa preservation artifact was not found: {preservationArtifactPath}");
        }

        if (string.IsNullOrWhiteSpace(expectedRestoreOperationId))
        {
            throw new InvalidOperationException("M-Pesa recovery rejected: expected restore operation identifier is required.");
        }

        if (!_dbContext.Database.IsRelational() || !_dbContext.Database.IsMySql())
        {
            throw new InvalidOperationException("M-Pesa preservation recovery is only supported on MySQL connections.");
        }

        string destinationDb = _dbContext.Database.GetDbConnection().Database ?? "relational";
        var localGate = InProcessRestoreLocks.GetOrAdd(destinationDb, _ => new SemaphoreSlim(1, 1));
        if (!await localGate.WaitAsync(0))
        {
            throw new InvalidOperationException($"Another restore/recovery operation is already in progress for database '{destinationDb}'.");
        }

        DbConnection pinnedConn = _dbContext.Database.GetDbConnection();
        bool openedHere = pinnedConn.State != ConnectionState.Open;
        string? lockName = null;
        bool lockAcquired = false;

        try
        {
            if (openedHere)
            {
                await pinnedConn.OpenAsync();
            }

            destinationDb = pinnedConn.Database;
            lockName = BuildAdvisoryLockName(destinationDb);
            await using (var lockCmd = pinnedConn.CreateCommand())
            {
                lockCmd.CommandText = "SELECT GET_LOCK(@lockName, 0);";
                var pLock = lockCmd.CreateParameter();
                pLock.ParameterName = "@lockName";
                pLock.Value = lockName;
                lockCmd.Parameters.Add(pLock);
                var lockResult = await lockCmd.ExecuteScalarAsync();
                if (lockResult == null || lockResult == DBNull.Value || Convert.ToInt32(lockResult) != 1)
                {
                    throw new InvalidOperationException($"Another operation holds the database advisory lock for '{destinationDb}'.");
                }
                lockAcquired = true;
            }

            await AppendRestoreJournalAsync("MpesaRecoveryStarted", destinationDb, preservationArtifactPath, null, recoveredBy, "Starting durable M-Pesa recovery from preservation artifact.", expectedRestoreOperationId);

            int restoredCount;
            try
            {
                restoredCount = await RestoreDurableMpesaTransactionsAsync(
                    pinnedConn,
                    destinationDb,
                    expectedRestoreOperationId,
                    preservationArtifactPath,
                    preservationArtifactPath,
                    null,
                    recoveredBy);
            }
            catch (Exception ex)
            {
                await AppendRestoreJournalAsync("MpesaRecoveryRejected", destinationDb, preservationArtifactPath, null, recoveredBy, ex.Message, expectedRestoreOperationId);
                throw;
            }

            await AppendRestoreJournalAsync("MpesaRecoveryCompleted", destinationDb, preservationArtifactPath, null, recoveredBy, $"Idempotent M-Pesa recovery completed ({restoredCount} rows inserted).", expectedRestoreOperationId);
            return restoredCount;
        }
        finally
        {
            if (lockAcquired && !string.IsNullOrEmpty(lockName))
            {
                try
                {
                    if (pinnedConn.State == ConnectionState.Open)
                    {
                        await using var relCmd = pinnedConn.CreateCommand();
                        relCmd.CommandText = "SELECT RELEASE_LOCK(@lockName);";
                        var pRel = relCmd.CreateParameter();
                        pRel.ParameterName = "@lockName";
                        pRel.Value = lockName;
                        relCmd.Parameters.Add(pRel);
                        await relCmd.ExecuteScalarAsync(CancellationToken.None);
                    }
                }
                catch
                {
                    await pinnedConn.DisposeAsync();
                }
            }

            if (openedHere && pinnedConn.State == ConnectionState.Open)
            {
                await pinnedConn.CloseAsync();
            }

            localGate.Release();
        }
    }

    private static async Task<string?> CreateDurableMpesaPreservationArtifactAsync(
        DbConnection conn,
        string dbName,
        string restoreOperationId,
        string sourceBackupPath,
        string backupDir)
    {
        await using var existsCmd = conn.CreateCommand();
        existsCmd.CommandText = @"
            SELECT COUNT(*) FROM information_schema.TABLES
            WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'mpesa_transactions' AND TABLE_TYPE = 'BASE TABLE';";
        var p = existsCmd.CreateParameter();
        p.ParameterName = "@db";
        p.Value = dbName;
        existsCmd.Parameters.Add(p);

        if (Convert.ToInt64(await existsCmd.ExecuteScalarAsync()) == 0)
        {
            return null;
        }

        string createSql;
        await using (var showCmd = conn.CreateCommand())
        {
            showCmd.CommandText = "SHOW CREATE TABLE `mpesa_transactions`;";
            await using var reader = await showCmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
            {
                return null;
            }
            createSql = reader.GetString(1);
        }

        var columns = await QueryNamesAsync(
            conn,
            "SELECT COLUMN_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'mpesa_transactions' ORDER BY ORDINAL_POSITION;",
            dbName);

        var rows = await ReadMpesaRowsAsync(conn, columns);
        var payload = new MpesaPreservationPayload(
            dbName,
            restoreOperationId,
            DateTime.UtcNow,
            Path.GetFileName(sourceBackupPath),
            "Active",
            createSql,
            columns,
            rows);
        string payloadJson = JsonSerializer.Serialize(payload);
        string sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson)));
        var artifact = new MpesaPreservationArtifact(payload, sha256);

        Directory.CreateDirectory(backupDir);
        string safeDb = string.Concat(dbName.Select(ch => char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_'));
        await SupersedePriorArtifactsForDatabaseAsync(backupDir, safeDb, dbName);
        string artifactPath = Path.Combine(backupDir, $"mpesa_preserve_{safeDb}_{Guid.NewGuid():N}.json");

        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(artifact));
        await using (var fs = new FileStream(artifactPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            await fs.WriteAsync(bytes);
            await fs.FlushAsync();
        }

        // Verify artifact readability, identity, state, and checksum before any destructive cleanup begins
        _ = await ReadAndVerifyMpesaArtifactAsync(artifactPath, dbName, restoreOperationId);
        return artifactPath;
    }

    private static async Task SupersedePriorArtifactsForDatabaseAsync(string backupDir, string safeDb, string dbName)
    {
        foreach (var path in Directory.GetFiles(backupDir, $"mpesa_preserve_{safeDb}_*.json"))
        {
            try
            {
                string raw = await File.ReadAllTextAsync(path, Encoding.UTF8);
                var existing = JsonSerializer.Deserialize<MpesaPreservationArtifact>(raw);
                if (existing?.Payload == null) continue;
                if (!string.Equals(existing.Payload.DatabaseName, dbName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(existing.Payload.State, "Active", StringComparison.Ordinal)) continue;

                var updatedPayload = existing.Payload with { State = "Superseded" };
                string updatedSha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(updatedPayload))));
                var updatedArtifact = new MpesaPreservationArtifact(updatedPayload, updatedSha);
                byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(updatedArtifact));
                await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
                await fs.WriteAsync(bytes);
                await fs.FlushAsync();
            }
            catch
            {
                // Do not alter unreadable/corrupted files; ReadAndVerifyMpesaArtifactAsync fails closed on them
            }
        }
    }

    private static async Task<MpesaPreservationPayload> ReadAndVerifyMpesaArtifactAsync(
        string artifactPath,
        string expectedDatabase,
        string expectedRestoreOperationId)
    {
        if (string.IsNullOrWhiteSpace(expectedDatabase))
        {
            throw new InvalidOperationException("M-Pesa preservation identity check failed: resolved destination database name is empty.");
        }

        if (string.IsNullOrWhiteSpace(expectedRestoreOperationId))
        {
            throw new InvalidOperationException("M-Pesa preservation identity check failed: expected restore operation ID is empty.");
        }

        string raw = await File.ReadAllTextAsync(artifactPath, Encoding.UTF8);
        var artifact = JsonSerializer.Deserialize<MpesaPreservationArtifact>(raw)
            ?? throw new InvalidOperationException("M-Pesa preservation artifact could not be deserialized.");

        if (artifact.Payload == null || string.IsNullOrWhiteSpace(artifact.PayloadSha256))
        {
            throw new InvalidOperationException("M-Pesa preservation artifact is malformed or missing integrity metadata.");
        }

        string computedSha = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(artifact.Payload))));

        if (!string.Equals(computedSha, artifact.PayloadSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("M-Pesa preservation artifact failed SHA-256 integrity verification.");
        }

        var payload = artifact.Payload;

        if (string.IsNullOrWhiteSpace(payload.DatabaseName))
        {
            throw new InvalidOperationException("M-Pesa preservation artifact is missing its destination database identity.");
        }

        if (!string.Equals(payload.DatabaseName.Trim(), expectedDatabase.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"M-Pesa preservation artifact database identity mismatch: artifact targets '{payload.DatabaseName}', current destination is '{expectedDatabase}'.");
        }

        if (string.IsNullOrWhiteSpace(payload.RestoreOperationId))
        {
            throw new InvalidOperationException("M-Pesa preservation artifact is missing its restore operation identifier.");
        }

        if (!string.Equals(payload.RestoreOperationId.Trim(), expectedRestoreOperationId.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"M-Pesa preservation artifact operation identity mismatch: artifact belongs to operation '{payload.RestoreOperationId}', expected '{expectedRestoreOperationId}'.");
        }

        if (!string.Equals(payload.State, "Active", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"M-Pesa preservation artifact is not active for recovery (State='{payload.State ?? "null"}').");
        }

        if (string.IsNullOrWhiteSpace(payload.CreateTableSql) || payload.Columns == null)
        {
            throw new InvalidOperationException("M-Pesa preservation artifact is missing required table schema metadata.");
        }

        return payload;
    }

    private static async Task<List<Dictionary<string, MpesaPreservedCell>>> ReadMpesaRowsAsync(
        DbConnection conn,
        IReadOnlyList<string> columns)
    {
        var rows = new List<Dictionary<string, MpesaPreservedCell>>();
        if (columns.Count == 0) return rows;

        string colSelect = string.Join(", ", columns.Select(c => $"`{c.Replace("`", "``")}`"));
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 300;
        cmd.CommandText = $"SELECT {colSelect} FROM `mpesa_transactions`;";

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, MpesaPreservedCell>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < columns.Count; i++)
            {
                row[columns[i]] = EncodeCellValue(reader.GetValue(i));
            }
            rows.Add(row);
        }

        return rows;
    }

    private static MpesaPreservedCell EncodeCellValue(object value) => value switch
    {
        null or DBNull => new("null", null),
        byte[] bytes => new("bytes", Convert.ToBase64String(bytes)),
        DateTime dt => new("datetime", dt.ToString("O", System.Globalization.CultureInfo.InvariantCulture)),
        decimal dec => new("decimal", dec.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        bool b => new("bool", b ? "1" : "0"),
        sbyte or byte or short or ushort or int or uint or long => new("int64", Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture)),
        float or double => new("double", Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture).ToString("R", System.Globalization.CultureInfo.InvariantCulture)),
        _ => new("string", Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture))
    };

    private static object DecodeCellValue(MpesaPreservedCell cell) => cell.Kind switch
    {
        "null" => DBNull.Value,
        "bytes" => Convert.FromBase64String(cell.Value ?? string.Empty),
        "datetime" => DateTime.Parse(cell.Value!, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind),
        "decimal" => decimal.Parse(cell.Value!, System.Globalization.CultureInfo.InvariantCulture),
        "bool" => cell.Value == "1",
        "int64" => long.Parse(cell.Value!, System.Globalization.CultureInfo.InvariantCulture),
        "double" => double.Parse(cell.Value!, System.Globalization.CultureInfo.InvariantCulture),
        _ => (object?)cell.Value ?? DBNull.Value
    };

    private static bool CellsEqual(MpesaPreservedCell a, MpesaPreservedCell b)
    {
        if (a.Kind == "null" && b.Kind == "null") return true;
        if (a.Kind == "null" || b.Kind == "null") return false;
        if (a.Kind == "decimal" && b.Kind == "decimal")
        {
            return decimal.Parse(a.Value!, System.Globalization.CultureInfo.InvariantCulture) ==
                   decimal.Parse(b.Value!, System.Globalization.CultureInfo.InvariantCulture);
        }
        return string.Equals(a.Kind, b.Kind, StringComparison.Ordinal) &&
               string.Equals(a.Value, b.Value, StringComparison.Ordinal);
    }

    private async Task<int> RestoreDurableMpesaTransactionsAsync(
        DbConnection conn,
        string dbName,
        string expectedRestoreOperationId,
        string artifactPath,
        string journalBackupPath,
        string? safetySnapshotPath,
        string performedBy)
    {
        var payload = await ReadAndVerifyMpesaArtifactAsync(artifactPath, dbName, expectedRestoreOperationId);

        await using var existsCmd = conn.CreateCommand();
        existsCmd.CommandText = @"
            SELECT COUNT(*) FROM information_schema.TABLES
            WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'mpesa_transactions' AND TABLE_TYPE = 'BASE TABLE';";
        var p = existsCmd.CreateParameter();
        p.ParameterName = "@db";
        p.Value = dbName;
        existsCmd.Parameters.Add(p);

        bool tableExists = Convert.ToInt64(await existsCmd.ExecuteScalarAsync()) > 0;

        if (!tableExists)
        {
            await using var fkCmd = conn.CreateCommand();
            fkCmd.CommandText = "SET FOREIGN_KEY_CHECKS = 0;";
            await fkCmd.ExecuteNonQueryAsync();
            try
            {
                await using var createCmd = conn.CreateCommand();
                createCmd.CommandText = payload.CreateTableSql;
                await createCmd.ExecuteNonQueryAsync();
            }
            finally
            {
                fkCmd.CommandText = "SET FOREIGN_KEY_CHECKS = 1;";
                await fkCmd.ExecuteNonQueryAsync();
            }
        }

        if (payload.Rows.Count == 0)
        {
            return 0;
        }

        var targetCols = await QueryNamesAsync(
            conn,
            "SELECT COLUMN_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'mpesa_transactions' ORDER BY ORDINAL_POSITION;",
            dbName);

        var commonCols = targetCols
            .Where(tc => payload.Columns.Contains(tc, StringComparer.OrdinalIgnoreCase))
            .ToList();

        if (commonCols.Count == 0)
        {
            return 0;
        }

        var existingRows = await ReadMpesaRowsAsync(conn, commonCols);
        var byId = new Dictionary<string, Dictionary<string, MpesaPreservedCell>>(StringComparer.Ordinal);
        var byTransId = new Dictionary<string, Dictionary<string, MpesaPreservedCell>>(StringComparer.OrdinalIgnoreCase);

        foreach (var exRow in existingRows)
        {
            if (exRow.TryGetValue("Id", out var idCell) && idCell.Kind != "null" && idCell.Value != null)
            {
                byId[idCell.Value] = exRow;
            }
            if (exRow.TryGetValue("TransId", out var tidCell) && tidCell.Kind != "null" && !string.IsNullOrEmpty(tidCell.Value))
            {
                byTransId[tidCell.Value] = exRow;
            }
        }

        var rowsToInsert = new List<Dictionary<string, MpesaPreservedCell>>();
        foreach (var liveRow in payload.Rows)
        {
            string? liveId = liveRow.TryGetValue("Id", out var idCell) ? idCell.Value : null;
            string? liveTransId = liveRow.TryGetValue("TransId", out var tidCell) ? tidCell.Value : null;

            Dictionary<string, MpesaPreservedCell>? idMatch = liveId != null && byId.TryGetValue(liveId, out var m1) ? m1 : null;
            Dictionary<string, MpesaPreservedCell>? tidMatch = !string.IsNullOrEmpty(liveTransId) && byTransId.TryGetValue(liveTransId, out var m2) ? m2 : null;

            if (idMatch == null && tidMatch == null)
            {
                rowsToInsert.Add(liveRow);
                continue;
            }

            bool sameTarget = idMatch != null && tidMatch != null ? ReferenceEquals(idMatch, tidMatch) : true;
            var matchedRow = idMatch ?? tidMatch!;
            bool identical = sameTarget && commonCols.All(c =>
                liveRow.TryGetValue(c, out var lv) &&
                matchedRow.TryGetValue(c, out var ev) &&
                CellsEqual(lv, ev));

            if (!identical)
            {
                string collisionKind = idMatch != null && tidMatch != null && !ReferenceEquals(idMatch, tidMatch)
                    ? "PrimaryKeyAndUniqueTransIdSplitCollision"
                    : idMatch != null
                        ? "PrimaryKeyIdCollision"
                        : "UniqueTransIdCollision";

                string details = $"M-Pesa {collisionKind} detected (LiveId={liveId ?? "null"}, LiveTransId='{liveTransId ?? "null"}'). Restore aborted to prevent silent overwrite or data loss.";
                await AppendRestoreJournalAsync("MpesaCollisionDetected", dbName, journalBackupPath, safetySnapshotPath, performedBy, details);
                throw new InvalidOperationException(details);
            }
        }

        if (rowsToInsert.Count == 0)
        {
            return 0;
        }

        string colList = string.Join(", ", commonCols.Select(c => $"`{c.Replace("`", "``")}`"));
        string paramList = string.Join(", ", commonCols.Select((_, idx) => $"@p{idx}"));
        string insertSql = $"INSERT INTO `mpesa_transactions` ({colList}) VALUES ({paramList});";

        int inserted = 0;
        foreach (var row in rowsToInsert)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 60;
            cmd.CommandText = insertSql;
            for (int i = 0; i < commonCols.Count; i++)
            {
                var param = cmd.CreateParameter();
                param.ParameterName = $"@p{i}";
                param.Value = DecodeCellValue(row[commonCols[i]]);
                cmd.Parameters.Add(param);
            }
            await cmd.ExecuteNonQueryAsync();
            inserted++;
        }

        return inserted;
    }

    private static async Task AssertConnectionDatabaseAsync(DbConnection conn, string expectedDatabase)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT DATABASE();";
        var currentDb = (await cmd.ExecuteScalarAsync())?.ToString();
        if (!string.Equals(currentDb, expectedDatabase, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Connection database mismatch: expected '{expectedDatabase}', active '{currentDb ?? "(null)"}'.");
        }
    }

    private static async Task DropAllDestinationSchemaObjectsAsync(DbConnection conn, string dbName)
    {
        var views = await QueryNamesAsync(conn, "SELECT TABLE_NAME FROM information_schema.VIEWS WHERE TABLE_SCHEMA = @db;", dbName);
        var triggers = await QueryNamesAsync(conn, "SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = @db;", dbName);
        var procedures = await QueryNamesAsync(conn, "SELECT ROUTINE_NAME FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @db AND ROUTINE_TYPE = 'PROCEDURE';", dbName);
        var functions = await QueryNamesAsync(conn, "SELECT ROUTINE_NAME FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @db AND ROUTINE_TYPE = 'FUNCTION';", dbName);
        var events = await QueryNamesAsync(conn, "SELECT EVENT_NAME FROM information_schema.EVENTS WHERE EVENT_SCHEMA = @db;", dbName);
        var tables = await QueryNamesAsync(conn, "SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = @db AND TABLE_TYPE = 'BASE TABLE';", dbName);

        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 300;
        cmd.CommandText = "SET FOREIGN_KEY_CHECKS = 0;";
        await cmd.ExecuteNonQueryAsync();

        try
        {
            foreach (var v in views)
            {
                cmd.CommandText = $"DROP VIEW IF EXISTS `{v.Replace("`", "``")}`;";
                await cmd.ExecuteNonQueryAsync();
            }
            foreach (var tr in triggers)
            {
                cmd.CommandText = $"DROP TRIGGER IF EXISTS `{tr.Replace("`", "``")}`;";
                await cmd.ExecuteNonQueryAsync();
            }
            foreach (var p in procedures)
            {
                cmd.CommandText = $"DROP PROCEDURE IF EXISTS `{p.Replace("`", "``")}`;";
                await cmd.ExecuteNonQueryAsync();
            }
            foreach (var f in functions)
            {
                cmd.CommandText = $"DROP FUNCTION IF EXISTS `{f.Replace("`", "``")}`;";
                await cmd.ExecuteNonQueryAsync();
            }
            foreach (var ev in events)
            {
                cmd.CommandText = $"DROP EVENT IF EXISTS `{ev.Replace("`", "``")}`;";
                await cmd.ExecuteNonQueryAsync();
            }
            foreach (var t in tables)
            {
                cmd.CommandText = $"DROP TABLE IF EXISTS `{t.Replace("`", "``")}`;";
                await cmd.ExecuteNonQueryAsync();
            }
        }
        finally
        {
            cmd.CommandText = "SET FOREIGN_KEY_CHECKS = 1;";
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task<List<string>> QueryNamesAsync(DbConnection conn, string sql, string dbName)
    {
        var list = new List<string>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var p = cmd.CreateParameter();
        p.ParameterName = "@db";
        p.Value = dbName;
        cmd.Parameters.Add(p);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(reader.GetString(0));
        }
        return list;
    }

    private static async Task ExecuteValidatedStatementsAsync(DbConnection conn, IReadOnlyList<string> statements)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 300;

        foreach (var stmt in statements)
        {
            cmd.CommandText = stmt;
            try
            {
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Error executing SQL restore statement: '{stmt[..Math.Min(100, stmt.Length)]}...': {ex.Message}", ex);
            }
        }
    }

    public async Task<RestoreValidationResultDto> VerifyBackupIntegrityAsync(string backupFilePath, string? password = null)
    {
        var result = new RestoreValidationResultDto { IsValid = true };

        if (!File.Exists(backupFilePath))
        {
            result.IsValid = false;
            result.ValidationErrors.Add("Backup file does not exist.");
            return result;
        }

        try
        {
            FlbHeader header;
            byte[] rawPayload;

            using (var fs = new FileStream(backupFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                (header, rawPayload) = FlbContainerReader.ReadContainer(fs);
            }

            byte[] compressedBytes;
            if (header.AlgorithmId == FlbHeader.AlgoAes256Gcm)
            {
                if (string.IsNullOrEmpty(password))
                {
                    result.IsValid = false;
                    result.ValidationErrors.Add("Archive is encrypted. A password is required to verify integrity.");
                    return result;
                }

                compressedBytes = BackupEncryptionService.Decrypt(
                    rawPayload,
                    password,
                    header.Salt,
                    header.Nonce,
                    header.Tag,
                    (int)header.IterationCount);
            }
            else
            {
                compressedBytes = rawPayload;
            }

            byte[] payloadBytes = BackupEncryptionService.Decompress(compressedBytes);

            if (!BackupIntegrityService.VerifyChecksum(payloadBytes, header.Checksum))
            {
                result.IsValid = false;
                result.ValidationErrors.Add("Payload SHA-256 checksum mismatch.");
                return result;
            }

            var (manifest, sqlScript) = BackupIntegrityService.UnpackPayload(payloadBytes);
            result.TablesVerified = manifest.TableCount;
            result.SchemaVersionMatched = manifest.SchemaVersion <= AppVersionInfo.ApplicationSchemaVersion;

            if (!result.SchemaVersionMatched)
            {
                result.IsValid = false;
                result.ValidationErrors.Add($"Backup schema version ({manifest.SchemaVersion}) is newer than application schema version ({AppVersionInfo.ApplicationSchemaVersion}).");
            }
        }
        catch (Exception ex)
        {
            result.IsValid = false;
            result.ValidationErrors.Add($"Integrity verification failed: {ex.Message}");
        }

        return await Task.FromResult(result);
    }

    public async Task<StartupBackupExecutionResultDto> CreateStartupBackupIfDueAsync(
        AutoBackupSchedule schedule,
        string? backupFolder,
        int cooldownMinutes,
        int retentionCount,
        string? encryptionPassword = null,
        string createdBy = "ServerScheduledJob")
    {
        if (schedule == AutoBackupSchedule.Disabled)
        {
            return new StartupBackupExecutionResultDto
            {
                Triggered = false,
                Reason = "AutoBackupSchedule is Disabled."
            };
        }

        if (schedule == AutoBackupSchedule.DailyOnExit)
        {
            return new StartupBackupExecutionResultDto
            {
                Triggered = false,
                Reason = "AutoBackupSchedule is DailyOnExit; startup backup skipped."
            };
        }

        string dir = string.IsNullOrWhiteSpace(backupFolder) ? GetDefaultBackupDirectory() : backupFolder;
        var history = await GetBackupHistoryAsync(dir);

        DateTime nowUtc = DateTime.UtcNow;
        var latestAutomated = history
            .Where(b => b.FileExists && (b.BackupType == BackupType.FullAutomatedStartup || b.BackupType == BackupType.FullAutomatedShutdown))
            .OrderByDescending(b => b.CreatedAtUtc)
            .FirstOrDefault();

        int effectiveCooldownMinutes = schedule == AutoBackupSchedule.Every12Hours
            ? Math.Max(720, Math.Clamp(cooldownMinutes, 0, 1440))
            : Math.Clamp(cooldownMinutes, 0, 1440);

        if (effectiveCooldownMinutes > 0 && latestAutomated != null)
        {
            var elapsed = nowUtc - latestAutomated.CreatedAtUtc;
            if (elapsed >= TimeSpan.Zero && elapsed < TimeSpan.FromMinutes(effectiveCooldownMinutes))
            {
                string reason = $"Startup backup skipped: latest automated snapshot '{latestAutomated.FileName}' was created {(int)elapsed.TotalMinutes}m ago (cooldown: {effectiveCooldownMinutes}m).";
                _logger.LogInfo(reason, "Backup", "StartupBackupThrottled", createdBy);
                return new StartupBackupExecutionResultDto
                {
                    Triggered = false,
                    Reason = reason,
                    LastAutomatedBackupUtc = latestAutomated.CreatedAtUtc
                };
            }
        }

        var created = await CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = dir,
            BackupType = BackupType.FullAutomatedStartup,
            CreatedBy = createdBy,
            EncryptionPassword = encryptionPassword
        });

        await PruneExcessBackupsAsync(dir, retentionCount, created.FileName);

        return new StartupBackupExecutionResultDto
        {
            Triggered = true,
            Reason = "Startup backup created successfully.",
            CreatedBackup = created,
            LastAutomatedBackupUtc = latestAutomated?.CreatedAtUtc
        };
    }

    public async Task<IReadOnlyList<BackupMetadataDto>> GetBackupHistoryAsync(string? backupFolder = null)
    {
        string dir = string.IsNullOrWhiteSpace(backupFolder) ? GetDefaultBackupDirectory() : backupFolder;
        if (!Directory.Exists(dir))
        {
            return [];
        }

        var files = Directory.GetFiles(dir, "*.flb").OrderByDescending(f => File.GetCreationTimeUtc(f));
        var list = new List<BackupMetadataDto>();
        var pinned = await LoadPinnedSetAsync(dir);

        foreach (var file in files)
        {
            try
            {
                var fi = new FileInfo(file);
                if (!fi.Exists)
                {
                    list.Add(new BackupMetadataDto
                    {
                        FileName = fi.Name,
                        FullPath = fi.FullName,
                        FileSizeBytes = 0,
                        FormattedSize = "File missing",
                        CreatedAtUtc = DateTime.UtcNow,
                        CreatedAtEat = ToEat(DateTime.UtcNow),
                        BackupType = BackupType.FullManual,
                        SnapshotCategory = ClassifySnapshotCategory(BackupType.FullManual, fi.Name),
                        FileExists = false
                    });
                    continue;
                }

                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                var (header, _) = FlbContainerReader.ReadContainer(fs);

                bool isSafety = fi.Name.StartsWith("pre_restore", StringComparison.OrdinalIgnoreCase);
                var bType = isSafety
                    ? BackupType.PreRestoreSnapshot
                    : (fi.Name.StartsWith("startup", StringComparison.OrdinalIgnoreCase)
                        ? BackupType.FullAutomatedStartup
                        : (fi.Name.StartsWith("shutdown", StringComparison.OrdinalIgnoreCase)
                            ? BackupType.FullAutomatedShutdown
                            : BackupType.FullManual));

                DateTime createdUtc = DateTime.SpecifyKind(fi.CreationTimeUtc, DateTimeKind.Utc);
                bool isPinned = pinned.Contains(fi.Name);
                list.Add(new BackupMetadataDto
                {
                    FileName = fi.Name,
                    FullPath = fi.FullName,
                    RelativePath = fi.Name,
                    FileSizeBytes = fi.Length,
                    FormattedSize = FormatBytes(fi.Length),
                    CreatedAtUtc = createdUtc,
                    CreatedAtEat = ToEat(createdUtc),
                    BackupType = bType,
                    SnapshotCategory = ClassifySnapshotCategory(bType, fi.Name),
                    IsEncrypted = header.AlgorithmId != FlbHeader.AlgoNone,
                    IsSafetySnapshot = isSafety,
                    IsPinned = isPinned,
                    IsProtected = isSafety || isPinned,
                    FileExists = true,
                    SchemaVersion = AppVersionInfo.ApplicationSchemaVersion,
                    ChecksumSha256 = Convert.ToHexString(header.Checksum),
                    ApplicationVersion = AppVersionInfo.Version
                });
            }
            catch
            {
                // Skip unreadable files
            }
        }

        return list;
    }

    public async Task<bool> DeleteBackupAsync(string backupFilePath, string deletedBy, bool isConfirmed)
    {
        var fi = new FileInfo(backupFilePath);
        if (!fi.Exists) return false;

        var dto = new BackupMetadataDto
        {
            FileName = fi.Name,
            FullPath = fi.FullName,
            IsSafetySnapshot = fi.Name.StartsWith("pre_restore", StringComparison.OrdinalIgnoreCase)
        };

        return await _retentionService.DeleteBackupManualAsync(dto, deletedBy, isConfirmed);
    }

    public async Task<int> EnforceRetentionPolicyAsync(string backupFolder, int retentionCount)
    {
        var result = await PruneExcessBackupsAsync(backupFolder, retentionCount);
        return result.PrunedCount;
    }

    // ------------------------------------------------------------------
    // Retention pruning, protection (pinning) and explicit Owner deletion
    // ------------------------------------------------------------------

    public const string RetentionActor = "System Retention";
    private const string ProtectionRegistryFileName = "backup_protection.json";
    private static readonly SemaphoreSlim ProtectionRegistryLock = new(1, 1);
    private static readonly SemaphoreSlim RetentionLock = new(1, 1);

    private sealed class BackupProtectionRegistry
    {
        public List<string> PinnedFileNames { get; set; } = [];
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    private static async Task<HashSet<string>> LoadPinnedSetAsync(string dir)
    {
        string path = Path.Combine(dir, ProtectionRegistryFileName);
        if (!File.Exists(path)) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string raw = await File.ReadAllTextAsync(path, Encoding.UTF8);
            var registry = JsonSerializer.Deserialize<BackupProtectionRegistry>(raw);
            return new HashSet<string>(registry?.PinnedFileNames ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            // Corrupted registry: display-only fallback. PruneExcessBackupsAsync refuses to prune while the registry is unreadable.
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static async Task<bool> IsProtectionRegistryReadableAsync(string dir)
    {
        string path = Path.Combine(dir, ProtectionRegistryFileName);
        if (!File.Exists(path)) return true;
        try
        {
            string raw = await File.ReadAllTextAsync(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<BackupProtectionRegistry>(raw) != null;
        }
        catch
        {
            return false;
        }
    }

    private static async Task SavePinnedSetAsync(string dir, HashSet<string> pinned)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, ProtectionRegistryFileName);
        string tmp = path + ".tmp";
        var registry = new BackupProtectionRegistry
        {
            PinnedFileNames = pinned.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            UpdatedAtUtc = DateTime.UtcNow
        };
        await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(registry, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
        File.Move(tmp, path, overwrite: true);
    }

    private static void TryDeletePartialArchive(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of a partially written archive
        }
    }

    public async Task<BackupPruneResultDto> PruneExcessBackupsAsync(string backupFolder, int retentionCount, string? newlyCreatedFileName = null)
    {
        string dir = string.IsNullOrWhiteSpace(backupFolder) ? GetDefaultBackupDirectory() : backupFolder;
        int effectiveRetention = Math.Max(1, retentionCount);
        var result = new BackupPruneResultDto { RetentionCount = effectiveRetention };

        // Never prune unless the newly registered archive is verified non-empty on disk
        if (!string.IsNullOrWhiteSpace(newlyCreatedFileName))
        {
            var newFile = new FileInfo(Path.Combine(dir, Path.GetFileName(newlyCreatedFileName)));
            if (!newFile.Exists || newFile.Length <= 0)
            {
                result.SkippedReason = $"New backup '{newlyCreatedFileName}' was not verified on disk; retention pruning skipped to preserve existing recovery points.";
                _logger.LogWarning(result.SkippedReason, "Retention", "PruneExcessBackups", RetentionActor);
                return result;
            }
        }

        await RetentionLock.WaitAsync();
        try
        {
            if (!await IsProtectionRegistryReadableAsync(dir))
            {
                result.SkippedReason = $"Backup protection registry '{ProtectionRegistryFileName}' is unreadable; retention pruning skipped so pinned archives are never deleted.";
                _logger.LogWarning(result.SkippedReason, "Retention", "PruneExcessBackups", RetentionActor);
                return result;
            }

            var history = (await GetBackupHistoryAsync(dir))
                .OrderByDescending(b => b.CreatedAtUtc)
                .ToList();

            var exempt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(newlyCreatedFileName)) exempt.Add(Path.GetFileName(newlyCreatedFileName));
            var latestValid = history.FirstOrDefault(b => b.FileExists && b.FileSizeBytes > 0);
            if (latestValid != null) exempt.Add(latestValid.FileName);

            var unprotected = history.Where(b => !b.IsProtected).ToList();
            int excess = unprotected.Count - effectiveRetention;
            if (excess <= 0)
            {
                return result;
            }

            var candidates = unprotected
                .Where(b => !exempt.Contains(b.FileName))
                .OrderBy(b => b.CreatedAtUtc)
                .Take(excess)
                .ToList();

            foreach (var backup in candidates)
            {
                bool fileWasMissing = !File.Exists(backup.FullPath);
                try
                {
                    if (!fileWasMissing)
                    {
                        File.Delete(backup.FullPath);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning($"Failed to prune backup file {backup.FileName}: {ex.Message}", "Retention", "PruneExcessBackups", RetentionActor);
                    continue;
                }

                result.PrunedCount++;
                result.PrunedFileNames.Add(backup.FileName);
                result.ReclaimedBytes += backup.FileSizeBytes;

                string metadataJson = JsonSerializer.Serialize(new
                {
                    FileName = backup.FileName,
                    SizeBytes = backup.FileSizeBytes,
                    FormattedSize = backup.FormattedSize,
                    SnapshotType = backup.SnapshotCategory,
                    CreatedAtUtc = backup.CreatedAtUtc,
                    BackupRetentionCount = effectiveRetention,
                    Reason = "RetentionLimitExceeded",
                    FileWasMissing = fileWasMissing,
                    TriggeredByBackup = newlyCreatedFileName
                });

                _logger.LogInfo($"Retention policy pruned backup: {backup.FileName} ({backup.FormattedSize})", "Retention", "PruneExcessBackups", RetentionActor);
                await _auditService.LogAsync(
                    "BackupRetentionPruned",
                    "Backup",
                    backup.FileName,
                    backup.FormattedSize,
                    null,
                    $"Retention pruned {backup.SnapshotCategory} backup '{backup.FileName}' ({backup.FormattedSize}); BackupRetentionCount={effectiveRetention}; Reason=RetentionLimitExceeded.",
                    RetentionActor,
                    metadataJson);
            }

            return result;
        }
        finally
        {
            RetentionLock.Release();
        }
    }

    public async Task<BackupProtectionToggleResultDto> ToggleBackupProtectionAsync(string backupFolder, string fileName)
    {
        string dir = string.IsNullOrWhiteSpace(backupFolder) ? GetDefaultBackupDirectory() : backupFolder;
        string safeName = Path.GetFileName(fileName ?? string.Empty);
        var target = (await GetBackupHistoryAsync(dir)).FirstOrDefault(b => string.Equals(b.FileName, safeName, StringComparison.OrdinalIgnoreCase));
        if (target == null)
        {
            return new BackupProtectionToggleResultDto { Success = false, FileName = safeName, Message = "Backup archive not found." };
        }

        if (target.IsSafetySnapshot)
        {
            return new BackupProtectionToggleResultDto
            {
                Success = false,
                FileName = target.FileName,
                Before = true,
                After = true,
                Message = "Pre-restore safety snapshots are always protected and cannot be unpinned."
            };
        }

        await ProtectionRegistryLock.WaitAsync();
        try
        {
            var pinned = await LoadPinnedSetAsync(dir);
            bool before = pinned.Contains(target.FileName);
            if (before) pinned.Remove(target.FileName);
            else pinned.Add(target.FileName);
            await SavePinnedSetAsync(dir, pinned);

            return new BackupProtectionToggleResultDto
            {
                Success = true,
                FileName = target.FileName,
                Before = before,
                After = !before,
                Message = !before
                    ? $"'{target.FileName}' is now pinned and excluded from automatic retention pruning."
                    : $"'{target.FileName}' was unpinned and is eligible for automatic retention pruning."
            };
        }
        finally
        {
            ProtectionRegistryLock.Release();
        }
    }

    public async Task<BackupDeletionResultDto> DeleteBackupArchiveAsync(string backupFolder, string fileName, string? confirmationPhrase)
    {
        string dir = string.IsNullOrWhiteSpace(backupFolder) ? GetDefaultBackupDirectory() : backupFolder;
        string safeName = Path.GetFileName(fileName ?? string.Empty);
        var history = await GetBackupHistoryAsync(dir);
        var target = history.FirstOrDefault(b => string.Equals(b.FileName, safeName, StringComparison.OrdinalIgnoreCase));
        if (target == null)
        {
            return new BackupDeletionResultDto { Success = false, ErrorCode = "NotFound", FileName = safeName, Message = "Backup archive not found." };
        }

        var baseResult = new BackupDeletionResultDto
        {
            FileName = target.FileName,
            SizeBytes = target.FileSizeBytes,
            SnapshotType = target.SnapshotCategory,
            WasProtected = target.IsProtected
        };

        int validCount = history.Count(b => b.FileExists && b.FileSizeBytes > 0);
        if (validCount <= 1 && target.FileExists && target.FileSizeBytes > 0)
        {
            baseResult.ErrorCode = "SoleBackup";
            baseResult.Message = "This is the only remaining valid backup. Create another backup before deleting it.";
            return baseResult;
        }

        if (target.IsProtected)
        {
            string typed = confirmationPhrase?.Trim() ?? string.Empty;
            bool confirmed = string.Equals(typed, "DELETE", StringComparison.Ordinal) ||
                             string.Equals(typed, target.FileName, StringComparison.Ordinal);
            if (!confirmed)
            {
                baseResult.ErrorCode = "ConfirmationRequired";
                baseResult.Message = $"'{target.FileName}' is protected. Type DELETE or the exact filename to confirm deletion.";
                return baseResult;
            }
        }

        try
        {
            if (File.Exists(target.FullPath))
            {
                File.Delete(target.FullPath);
            }
        }
        catch (Exception ex)
        {
            baseResult.ErrorCode = "IoError";
            baseResult.Message = $"Unable to delete backup archive: {ex.Message}";
            return baseResult;
        }

        if (target.IsPinned)
        {
            await ProtectionRegistryLock.WaitAsync();
            try
            {
                var pinned = await LoadPinnedSetAsync(dir);
                if (pinned.Remove(target.FileName)) await SavePinnedSetAsync(dir, pinned);
            }
            finally
            {
                ProtectionRegistryLock.Release();
            }
        }

        baseResult.Success = true;
        baseResult.Message = $"Backup '{target.FileName}' deleted.";
        return baseResult;
    }

    private static string ClassifySnapshotCategory(BackupType backupType, string fileName)
    {
        if (backupType == BackupType.PreRestoreSnapshot || fileName.StartsWith("pre_restore", StringComparison.OrdinalIgnoreCase))
            return "PreRestoreSafety";
        if (backupType == BackupType.FullAutomatedStartup || fileName.StartsWith("startup", StringComparison.OrdinalIgnoreCase))
            return "Startup";
        if (backupType == BackupType.FullAutomatedShutdown || fileName.StartsWith("shutdown", StringComparison.OrdinalIgnoreCase))
            return "Shutdown";
        if (fileName.StartsWith("scheduled", StringComparison.OrdinalIgnoreCase))
            return "Scheduled";
        return "Manual";
    }

    private static DateTime ToEat(DateTime utcTime)
        => DateTime.SpecifyKind(utcTime, DateTimeKind.Utc).AddHours(3);

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{(bytes / 1024.0):F1} KB";
        return $"{(bytes / (1024.0 * 1024.0)):F2} MB";
    }
}
