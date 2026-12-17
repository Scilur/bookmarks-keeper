namespace BookmarksReader.WebApp.ViewModels;

/// <summary>Page listing the bookmarks that sit directly in one folder.</summary>
/// <param name="Code">Import code, used for the API calls and for the link back.</param>
/// <param name="FolderId">Folder whose links are shown.</param>
/// <param name="Path">Comma separated ancestor identifiers, so the tree can reopen the same branch.</param>
public sealed record FolderLinksViewModel(string Code, long FolderId, string? Path);
