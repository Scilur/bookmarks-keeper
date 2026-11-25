namespace BookmarksReader.Services.Descriptions;

/// <summary>Result of processing one link URL.</summary>
/// <param name="IsSuccess">Whether the processor completed without errors.</param>
/// <param name="Description">JSON document produced by the processor; used when <paramref name="IsSuccess"/> is <see langword="true"/>.</param>
/// <param name="Errors">Error text produced by the processor; used when <paramref name="IsSuccess"/> is <see langword="false"/>.</param>
public sealed record LinkProcessingResult(bool IsSuccess, string? Description, string? Errors)
{
    /// <summary>Creates a failed result with an error message.</summary>
    public static LinkProcessingResult Failed(string error) => new(false, null, error);
}
