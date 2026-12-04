using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("fleet.view", "drivers.view", "fleet.manage", "drivers.manage")]
[Route("api/[controller]")]
public class DocumentsController(
    IVehicleDocumentService documentService,
    IWebHostEnvironment webHostEnvironment) : ControllerBase
{
    private readonly IVehicleDocumentService _documentService = documentService;
    private readonly IWebHostEnvironment _webHostEnvironment = webHostEnvironment;

    [HttpGet]
    public async Task<IActionResult> GetDocuments([FromQuery] int? vehicleId = null)
    {
        if (vehicleId.HasValue)
        {
            var docs = await _documentService.GetDocumentsForVehicleAsync(vehicleId.Value);
            return Ok(docs);
        }
        var expiring = await _documentService.GetExpiringDocumentsAsync(365);
        return Ok(expiring);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetDocument(int id)
    {
        var doc = await _documentService.GetDocumentByIdAsync(id);
        if (doc == null) return NotFound(new { message = "Document not found." });
        return Ok(doc);
    }

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary()
    {
        var summary = await _documentService.GetExpirySummaryAsync();
        return Ok(summary);
    }

    [HttpPost]
    [RequirePermission("fleet.manage", "drivers.manage")]
    public async Task<IActionResult> AddDocument([FromBody] CreateVehicleDocumentDto dto)
    {
        var result = await _documentService.AddDocumentAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPut("{id}")]
    [RequirePermission("fleet.manage", "drivers.manage")]
    public async Task<IActionResult> UpdateDocument(int id, [FromBody] UpdateVehicleDocumentDto dto)
    {
        if (id != dto.Id) return BadRequest(new { message = "Document ID mismatch." });
        var result = await _documentService.UpdateDocumentAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpDelete("{id}")]
    [RequirePermission("fleet.manage", "drivers.manage")]
    public async Task<IActionResult> DeleteDocument(int id)
    {
        var result = await _documentService.DeleteDocumentAsync(id);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(new { success = true });
    }

    [HttpPost("{id}/file")]
    [RequirePermission("fleet.manage", "drivers.manage")]
    public async Task<IActionResult> UploadDocumentFile(int id, [FromForm] IFormFile? file)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { message = "No document file provided." });

        if (file.Length > 10 * 1024 * 1024)
            return BadRequest(new { message = "File size cannot exceed 10MB." });

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        var allowedExtensions = new[] { ".pdf", ".jpg", ".jpeg", ".png", ".webp" };
        if (!allowedExtensions.Contains(ext))
            return BadRequest(new { message = "Only PDF, JPG, PNG, and WebP files are allowed." });

        var doc = await _documentService.GetDocumentByIdAsync(id);
        if (doc == null)
            return NotFound(new { message = "Document not found." });

        var webRoot = _webHostEnvironment.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        var uploadsFolder = Path.Combine(webRoot, "uploads", "documents");
        if (!Directory.Exists(uploadsFolder))
        {
            Directory.CreateDirectory(uploadsFolder);
        }

        var fileName = $"doc_{id}_{DateTime.UtcNow.Ticks}{ext}";
        var physicalPath = Path.Combine(uploadsFolder, fileName);

        using (var stream = new FileStream(physicalPath, FileMode.Create))
        {
            await file.CopyToAsync(stream);
        }

        // Delete old file if present
        if (!string.IsNullOrEmpty(doc.FilePath) && doc.FilePath.StartsWith("/uploads/documents/"))
        {
            var oldPhysicalPath = Path.Combine(webRoot, doc.FilePath.TrimStart('/'));
            if (System.IO.File.Exists(oldPhysicalPath))
            {
                try { System.IO.File.Delete(oldPhysicalPath); } catch { }
            }
        }

        var publicUrl = $"/uploads/documents/{fileName}";
        var updateResult = await _documentService.UpdateDocumentFileAsync(id, publicUrl);
        if (!updateResult.IsSuccess)
        {
            return BadRequest(new { message = updateResult.ErrorMessage });
        }

        return Ok(new { success = true, filePath = publicUrl, document = updateResult.Value });
    }
}
