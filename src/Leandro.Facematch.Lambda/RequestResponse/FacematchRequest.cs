namespace Leandro.Facematch.Lambda.RequestResponse;

/// <summary>
/// Cada lado (source/target) pode vir como Base64 OU como bucket+key S3. Os modos podem ser misturados.
/// </summary>
public record FacematchRequest
{
    public string? SourceImageBase64 { get; init; }
    public string? TargetImageBase64 { get; init; }
    public string? SourceBucketName { get; init; }
    public string? TargetBucketName { get; init; }
    public string? SourceImageKey { get; init; }
    public string? TargetImageKey { get; init; }
    public float MinSimilarity { get; init; }
    public float MinConfidence { get; init; }
}
