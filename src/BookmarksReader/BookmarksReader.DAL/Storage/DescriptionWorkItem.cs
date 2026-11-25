namespace BookmarksReader.DAL.Storage;

/// <summary>A pending description row taken for processing.</summary>
/// <param name="Id">Identifier of the description row.</param>
/// <param name="Url">URL the description is collected for.</param>
public sealed record DescriptionWorkItem(long Id, string Url);
