using Microsoft.AspNetCore.Mvc;

namespace FleetLedger.Web.Controllers;

public class HomeController : Controller
{
    public IActionResult Index()
    {
        return View();
    }

    [HttpGet("/allocations")]
    public IActionResult AllocationsRedirect() => Redirect("/remittances");

    [HttpGet("/documents")]
    public IActionResult DocumentsRedirect() => Redirect("/vehicles");
}
