using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BookmarksReader.WebApp.Controllers;

/// <summary>Import list and import details pages; all data is loaded from the API through the gateway.</summary>
[Authorize]
public sealed class ImportsController : Controller
{
    public IActionResult Index() => View();

    public IActionResult Details(string id) => View(model: id);
}
