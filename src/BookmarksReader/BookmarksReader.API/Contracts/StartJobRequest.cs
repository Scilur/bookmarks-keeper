namespace BookmarksReader.API.Contracts;

/// <summary>Body of the job start endpoint.</summary>
/// <param name="Type">Job type identifier, for example <c>descriptions</c>.</param>
/// <param name="Code">Import code; empty or missing means all imports.</param>
/// <param name="Mode"><c>pending</c> (default), <c>all</c> or <c>failed</c>; a restart needs a code.</param>
public sealed record StartJobRequest(string? Type, string? Code, string? Mode = null);
