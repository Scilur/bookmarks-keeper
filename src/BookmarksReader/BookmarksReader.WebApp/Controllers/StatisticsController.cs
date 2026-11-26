using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BookmarksReader.WebApp.Controllers;

/// <summary>Processing statistics of the imports.</summary>
[Authorize]
public sealed class StatisticsController : Controller
{
    public IActionResult Index() => View();
}
