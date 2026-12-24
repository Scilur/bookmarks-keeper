using Microsoft.AspNetCore.Authorization;
using BookmarksReader.WebApp.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace BookmarksReader.WebApp.Controllers;

/// <summary>Import list and import details pages; all data is loaded from the API through the gateway.</summary>
[Authorize]
public sealed class ImportsController : Controller
{
    public IActionResult Index() => View();

    public IActionResult Details(string id) => View(model: id);

    /// <summary>Bookmarks that sit directly in one folder, with a link back to the folder tree.</summary>
    public IActionResult FolderLinks(string code, long folderId, string? path) =>
        View(model: new FolderLinksViewModel(code, folderId, path));
}
