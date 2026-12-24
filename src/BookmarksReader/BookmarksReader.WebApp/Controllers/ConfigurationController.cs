using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BookmarksReader.WebApp.Controllers;

/// <summary>Editable site settings.</summary>
[Authorize]
public sealed class ConfigurationController : Controller
{
    public IActionResult Index() => View();
}
