using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BookmarksReader.WebApp.Controllers;

/// <summary>Start, stop and monitor the background jobs.</summary>
[Authorize]
public sealed class JobsController : Controller
{
    public IActionResult Index() => View();
}
