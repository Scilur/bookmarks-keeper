using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace BookmarksReader.WebApp.Hubs;

/// <summary>
/// Pushes background job progress to the browser. The browser never talks to the API directly:
/// the token stays on the server and the job stream is relayed by <c>JobUpdatesRelay</c>.
/// </summary>
[Authorize]
public sealed class JobsHub : Hub
{
}
