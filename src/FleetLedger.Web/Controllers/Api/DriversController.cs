using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("drivers.view", "drivers.manage")]
[Route("api/[controller]")]
public class DriversController(
    IDriverService driverService,
    FleetLedgerDbContext dbContext,
    IWebHostEnvironment webHostEnvironment) : ControllerBase
{
    private readonly IDriverService _driverService = driverService;
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IWebHostEnvironment _webHostEnvironment = webHostEnvironment;

    [HttpGet]
    public async Task<IActionResult> GetDrivers([FromQuery] string? searchTerm = null, [FromQuery] DriverStatus? status = null)
    {
        var list = await _driverService.GetDriversAsync(searchTerm, status);
        return Ok(list);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetDriver(int id)
    {
        var detail = await _driverService.GetDriverDetailAsync(id);
        if (detail == null) return NotFound();
        return Ok(detail);
    }

    [HttpGet("{id}/details-comprehensive")]
    public async Task<IActionResult> GetDriverComprehensive(int id)
    {
        var detail = await _driverService.GetDriverComprehensiveDetailAsync(id);
        if (detail == null)
            return NotFound(new { message = "Driver not found." });
        return Ok(detail);
    }

    [HttpGet("{id}/statement")]
    public async Task<IActionResult> GetDriverStatement(
        int id,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] string? format = "json")
    {
        var end = (toDate ?? DateTime.UtcNow.Date).Date;
        var start = (fromDate ?? new DateTime(end.Year, end.Month, 1)).Date;
        var stmt = await _driverService.GetDriverStatementAsync(id, start, end);
        if (stmt == null) return NotFound(new { message = "Driver not found." });

        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"Driver Statement,{stmt.DriverName},{stmt.FromDate:yyyy-MM-dd},{stmt.ToDate:yyyy-MM-dd}");
            sb.AppendLine("Section,Date,Vehicle/Reference,Type/Status,Target/Amount,Remitted/Balance");
            foreach (var s in stmt.Shifts)
                sb.AppendLine($"Shift,{s.Date:yyyy-MM-dd},{s.VehicleRegistration},{s.Status},{s.IndicativeTarget:F2},{s.RemittedAmount:F2}");
            foreach (var l in stmt.LoanMovements)
                sb.AppendLine($"Loan,{l.Date:yyyy-MM-dd},{l.Reference},{l.Type},{l.Amount:F2},{l.BalanceAfter:F2}");
            foreach (var sv in stmt.SavingsMovements)
                sb.AppendLine($"Savings,{sv.Date:yyyy-MM-dd},{sv.Reference},{sv.Type},{sv.Amount:F2},{sv.BalanceAfter:F2}");
            return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"driver-statement-{id}-{start:yyyyMMdd}.csv");
        }

        return Ok(stmt);
    }

    [HttpPost("{id}/status")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> ChangeStatus(int id, [FromBody] ChangeDriverStatusDto dto)
    {
        if (id != dto.DriverId) return BadRequest(new { message = "Driver ID mismatch." });
        var result = await _driverService.ChangeDriverStatusAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(new { success = true });
    }

    [HttpDelete("{id}")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> DeleteDriver(int id)
    {
        var result = await _driverService.DeleteDriverAsync(id);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(new { success = true });
    }

    [HttpPost]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> CreateDriver([FromBody] CreateDriverDto dto)
    {
        var result = await _driverService.CreateDriverAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPut("{id}")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> UpdateDriver(int id, [FromBody] UpdateDriverDto dto)
    {
        if (id != dto.Id) return BadRequest(new { message = "Driver ID mismatch." });
        var result = await _driverService.UpdateDriverAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpGet("{id}/routes")]
    public async Task<IActionResult> GetDriverRoutes(int id)
        => Ok(await _driverService.GetDriverRoutesAsync(id));

    [HttpPost("{id}/assign-route")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> AssignDriverRoute(int id, [FromBody] AssignDriverRouteDto dto)
    {
        var actor = User?.Identity?.Name ?? "Owner";
        var result = await _driverService.AssignDriverRouteAsync(id, dto, actor);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { message = result.ErrorMessage });
    }

    [HttpGet("{id}/incidents")]
    public async Task<IActionResult> GetDriverIncidents(int id)
        => Ok(await _driverService.GetDriverIncidentsAsync(id));

    [HttpPost("{id}/incidents")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> CreateDriverIncident(int id, [FromBody] CreateDriverIncidentDto dto)
    {
        var actor = User?.Identity?.Name ?? dto.CreatedBy ?? "Owner";
        var result = await _driverService.CreateDriverIncidentAsync(id, dto with { CreatedBy = actor });
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { message = result.ErrorMessage });
    }

    [HttpPatch("{id}/incidents/{incidentId}/resolve")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> ResolveDriverIncident(int id, int incidentId, [FromBody] ResolveDriverIncidentDto dto)
    {
        var result = await _driverService.ResolveDriverIncidentAsync(id, incidentId, dto);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { message = result.ErrorMessage });
    }

    [HttpGet("{id}/performance")]
    public async Task<IActionResult> GetDriverPerformance(
        int id,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null)
    {
        var perf = await _driverService.GetDriverPerformanceAsync(id, from, to);
        if (perf == null) return NotFound(new { message = "Driver not found." });
        return Ok(perf);
    }

    [HttpGet("aliases")]
    public async Task<IActionResult> GetAllAliases()
    {
        var aliases = await _dbContext.DriverPaymentNames
            .Include(a => a.Driver)
            .OrderBy(a => a.Driver.FullName)
            .Select(a => new
            {
                id = a.Id,
                driverId = a.DriverId,
                driverName = a.Driver.FullName,
                recognizedName = a.RecognizedName,
                isPrimary = a.IsPrimary
            })
            .ToListAsync();

        return Ok(aliases);
    }

    [HttpPost("{id}/aliases")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> AddAlias(int id, [FromBody] AddAliasRequest request)
    {
        var result = await _driverService.AddAliasAsync(id, request.RecognizedName, request.IsPrimary);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpGet("aliases/{aliasId}")]
    public async Task<IActionResult> GetAliasById(int aliasId)
    {
        var alias = await _dbContext.DriverPaymentNames
            .Include(a => a.Driver)
            .Where(a => a.Id == aliasId)
            .Select(a => new
            {
                id = a.Id,
                driverId = a.DriverId,
                driverName = a.Driver.FullName,
                recognizedName = a.RecognizedName,
                isPrimary = a.IsPrimary
            })
            .FirstOrDefaultAsync();

        if (alias == null) return NotFound(new { message = "Alias not found." });
        return Ok(alias);
    }

    [HttpPut("aliases/{aliasId}")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> UpdateAlias(int aliasId, [FromBody] UpdateAliasRequest request)
    {
        var result = await _driverService.UpdateAliasAsync(aliasId, request.DriverId, request.RecognizedName, request.IsPrimary);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpDelete("aliases/{aliasId}")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> RemoveAlias(int aliasId)
    {
        var result = await _driverService.RemoveAliasAsync(aliasId);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(new { success = true });
    }

    [HttpPost("{id}/photo")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> UploadPhoto(int id, [FromForm] IFormFile? photo)
    {
        if (photo == null || photo.Length == 0)
            return BadRequest(new { message = "No image file provided." });

        if (!ValidateUploadedFile(photo, AllowedPhotoExtensions, MaxPhotoBytes, out string validatedExt, out string? uploadError))
            return BadRequest(new { message = uploadError });

        var driver = await _dbContext.Drivers.FindAsync(id);
        if (driver == null)
            return NotFound(new { message = "Driver not found." });

        var webRoot = _webHostEnvironment?.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        var uploadsFolder = Path.Combine(webRoot, "uploads", "drivers");
        if (!Directory.Exists(uploadsFolder))
        {
            Directory.CreateDirectory(uploadsFolder);
        }

        var fileName = $"{Guid.NewGuid():N}{validatedExt}";
        var filePath = Path.Combine(uploadsFolder, fileName);

        using (var stream = new FileStream(filePath, FileMode.Create))
        {
            await photo.CopyToAsync(stream);
        }

        if (!string.IsNullOrEmpty(driver.PhotoUrl) && driver.PhotoUrl.StartsWith("/uploads/drivers/"))
        {
            var oldPath = Path.Combine(webRoot, driver.PhotoUrl.TrimStart('/'));
            if (System.IO.File.Exists(oldPath))
            {
                try { System.IO.File.Delete(oldPath); } catch { }
            }
        }

        driver.PhotoUrl = $"/uploads/drivers/{fileName}";
        await _dbContext.SaveChangesAsync();

        return Ok(new { success = true, photoUrl = driver.PhotoUrl });
    }

    [HttpPost("{id}/compliance")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> AddCompliance(int id, [FromForm] AddComplianceRequest request)
    {
        var driver = await _dbContext.Drivers.FindAsync(id);
        if (driver == null) return NotFound();

        if (string.IsNullOrWhiteSpace(request.DocumentType))
            return BadRequest(new { message = "Document Type is required." });

        if (string.IsNullOrWhiteSpace(request.ReferenceNumber))
            return BadRequest(new { message = "Reference / Badge / Document Number is required." });

        var lowerType = request.DocumentType.ToLowerInvariant();
        var isPermanent = lowerType.Contains("national id") || lowerType.Contains("id copy") || lowerType.Contains("birth") || lowerType.Contains("contract") || lowerType.Contains("agreement");
        if (!isPermanent && request.ExpiryDate == null)
            return BadRequest(new { message = $"Expiry date is mandatory for {request.DocumentType}." });

        if (request.DocumentFile == null || request.DocumentFile.Length == 0)
            return BadRequest(new { message = "A document file (Image or PDF) upload is required when adding a new document." });

        string? documentUrl = null;
        if (request.DocumentFile != null && request.DocumentFile.Length > 0)
        {
            if (!ValidateUploadedFile(request.DocumentFile, AllowedComplianceExtensions, MaxComplianceBytes, out string validatedExt, out string? uploadError))
                return BadRequest(new { message = uploadError });

            var webRoot = _webHostEnvironment?.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
            var uploadsFolder = Path.Combine(webRoot, "uploads", "compliance");
            Directory.CreateDirectory(uploadsFolder);

            var fileName = $"{Guid.NewGuid():N}{validatedExt}";
            var filePath = Path.Combine(uploadsFolder, fileName);

            using (var stream = new FileStream(filePath, FileMode.Create))
            {
                await request.DocumentFile.CopyToAsync(stream);
            }
            documentUrl = $"/uploads/compliance/{fileName}";
        }

        var complianceRecord = new FleetLedger.Domain.Entities.DriverComplianceRecord
        {
            DriverId = id,
            DocumentType = request.DocumentType,
            ReferenceNumber = request.ReferenceNumber.Trim(),
            ExpiryDate = request.ExpiryDate,
            Status = request.Status,
            Notes = request.Notes,
            DocumentUrl = documentUrl
        };

        _dbContext.DriverComplianceRecords.Add(complianceRecord);
        await _dbContext.SaveChangesAsync();

        return Ok(new { success = true });
    }

    [HttpPut("{id}/compliance/{complianceId}")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> UpdateCompliance(int id, int complianceId, [FromForm] UpdateComplianceRequest request)
    {
        var record = await _dbContext.DriverComplianceRecords.FirstOrDefaultAsync(c => c.Id == complianceId && c.DriverId == id);
        if (record == null) return NotFound(new { message = "Driver compliance document not found." });

        if (string.IsNullOrWhiteSpace(request.DocumentType))
            return BadRequest(new { message = "Document Type is required." });

        if (string.IsNullOrWhiteSpace(request.ReferenceNumber))
            return BadRequest(new { message = "Reference / Badge / Document Number is required." });

        var lowerType = request.DocumentType.ToLowerInvariant();
        var isPermanent = lowerType.Contains("national id") || lowerType.Contains("id copy") || lowerType.Contains("birth") || lowerType.Contains("contract") || lowerType.Contains("agreement");
        if (!isPermanent && request.ExpiryDate == null)
            return BadRequest(new { message = $"Expiry date is mandatory for {request.DocumentType}." });

        if (string.IsNullOrEmpty(record.DocumentUrl) && (request.DocumentFile == null || request.DocumentFile.Length == 0))
            return BadRequest(new { message = "A document file (Image or PDF) is required." });

        if (request.DocumentFile != null && request.DocumentFile.Length > 0)
        {
            if (!ValidateUploadedFile(request.DocumentFile, AllowedComplianceExtensions, MaxComplianceBytes, out string validatedExt, out string? uploadError))
                return BadRequest(new { message = uploadError });

            var webRoot = _webHostEnvironment?.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
            var uploadsFolder = Path.Combine(webRoot, "uploads", "compliance");
            Directory.CreateDirectory(uploadsFolder);

            var fileName = $"{Guid.NewGuid():N}{validatedExt}";
            var filePath = Path.Combine(uploadsFolder, fileName);

            using (var stream = new FileStream(filePath, FileMode.Create))
            {
                await request.DocumentFile.CopyToAsync(stream);
            }

            // Remove old file if it existed locally
            if (!string.IsNullOrEmpty(record.DocumentUrl) && record.DocumentUrl.StartsWith("/uploads/compliance/"))
            {
                try
                {
                    var oldFilePath = Path.Combine(webRoot, record.DocumentUrl.TrimStart('/'));
                    if (System.IO.File.Exists(oldFilePath))
                    {
                        System.IO.File.Delete(oldFilePath);
                    }
                }
                catch { /* Ignore deletion error */ }
            }

            record.DocumentUrl = $"/uploads/compliance/{fileName}";
        }

        record.DocumentType = request.DocumentType;
        record.ReferenceNumber = request.ReferenceNumber;
        record.ExpiryDate = request.ExpiryDate;
        record.Status = request.Status;
        record.Notes = request.Notes;
        record.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();

        return Ok(new { success = true });
    }

    [HttpDelete("{id}/compliance/{complianceId}")]
    [RequirePermission("drivers.manage")]
    public async Task<IActionResult> DeleteCompliance(int id, int complianceId)
    {
        var record = await _dbContext.DriverComplianceRecords.FirstOrDefaultAsync(c => c.Id == complianceId && c.DriverId == id);
        if (record == null) return NotFound(new { message = "Driver compliance document not found." });

        // Remove physical file if it exists
        if (!string.IsNullOrEmpty(record.DocumentUrl) && record.DocumentUrl.StartsWith("/uploads/compliance/"))
        {
            try
            {
                var filePath = Path.Combine(_webHostEnvironment.WebRootPath, record.DocumentUrl.TrimStart('/'));
                if (System.IO.File.Exists(filePath))
                {
                    System.IO.File.Delete(filePath);
                }
            }
            catch { /* Ignore deletion error */ }
        }

        _dbContext.DriverComplianceRecords.Remove(record);
        await _dbContext.SaveChangesAsync();

        return Ok(new { success = true });
    }

    private const long MaxPhotoBytes = 5 * 1024 * 1024;
    private const long MaxComplianceBytes = 10 * 1024 * 1024;
    private static readonly string[] AllowedPhotoExtensions = [".jpg", ".jpeg", ".png", ".webp"];
    private static readonly string[] AllowedComplianceExtensions = [".pdf", ".jpg", ".jpeg", ".png"];

    private static bool ValidateUploadedFile(
        IFormFile file,
        string[] allowedExtensions,
        long maxBytes,
        out string validatedExtension,
        out string? error)
    {
        validatedExtension = string.Empty;
        error = null;

        if (file.Length <= 0 || file.Length > maxBytes)
        {
            error = $"File size must be between 1 byte and {maxBytes / (1024 * 1024)} MB.";
            return false;
        }

        string ext = Path.GetExtension(file.FileName ?? string.Empty).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(ext) || !allowedExtensions.Contains(ext))
        {
            error = $"Unsupported file type '{ext}'. Allowed types: {string.Join(", ", allowedExtensions)}.";
            return false;
        }

        string contentType = (file.ContentType ?? string.Empty).ToLowerInvariant();
        if (contentType.Contains("html") || contentType.Contains("svg") || contentType.Contains("javascript") || contentType.Contains("executable"))
        {
            error = "Disallowed file content type.";
            return false;
        }

        byte[] header = new byte[12];
        int bytesRead;
        using (var stream = file.OpenReadStream())
        {
            bytesRead = stream.Read(header, 0, header.Length);
        }

        bool validMagic = ext switch
        {
            ".pdf" => bytesRead >= 4 && header[0] == 0x25 && header[1] == 0x50 && header[2] == 0x44 && header[3] == 0x46,
            ".png" => bytesRead >= 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47,
            ".jpg" or ".jpeg" => bytesRead >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
            ".webp" => bytesRead >= 12 && header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46 &&
                       header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50,
            _ => false
        };

        if (!validMagic)
        {
            error = $"File content does not match the '{ext}' file format.";
            return false;
        }

        validatedExtension = ext;
        return true;
    }
}

public class AddAliasRequest
{
    public string RecognizedName { get; set; } = string.Empty;
    public bool IsPrimary { get; set; }
}

public class UpdateAliasRequest
{
    public int DriverId { get; set; }
    public string RecognizedName { get; set; } = string.Empty;
    public bool IsPrimary { get; set; }
}

public class AddComplianceRequest
{
    public string DocumentType { get; set; } = string.Empty;
    public string? ReferenceNumber { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public string Status { get; set; } = "Active";
    public string? Notes { get; set; }
    public IFormFile? DocumentFile { get; set; }
}

public class UpdateComplianceRequest
{
    public string DocumentType { get; set; } = string.Empty;
    public string? ReferenceNumber { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public string Status { get; set; } = "Active";
    public string? Notes { get; set; }
    public IFormFile? DocumentFile { get; set; }
}
