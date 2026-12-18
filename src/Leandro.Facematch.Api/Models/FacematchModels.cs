namespace Leandro.Facematch.Api.Models;

/// <summary>
/// Um lado da comparação. Informe Base64 OU (BucketName + ImageKey).
/// Se Base64 e bucket vierem juntos, Base64 vence.
/// </summary>
public record ImageInput(string? Base64, string? BucketName, string? ImageKey);

/// <summary>
/// Entrada única, modos combináveis:
///  - Source/Target Base64 + Base64
///  - Source/Target bucket + bucket
///  - Source bucket + Target Base64 (ou inverso)
///  - Documento informado sem Source: Source = {OldSelfiesFolder}/{documento}.jpg no bucket padrão
/// UploadBase64ToS3=true: Base64 é enviado ao S3 ({ComparisonFolder}/...) e o gateway recebe só as keys.
/// </summary>
public record FacematchCompareRequest(
    ImageInput? Source,
    ImageInput? Target,
    string? Documento,
    bool UploadBase64ToS3 = false,
    float? MinSimilarity = null,
    float? MinConfidence = null);

/// <summary>Payload enviado ao API Gateway (mesmo contrato da Lambda).</summary>
public record GatewayRequest(
    string? SourceImageBase64,
    string? TargetImageBase64,
    string? SourceBucketName,
    string? TargetBucketName,
    string? SourceImageKey,
    string? TargetImageKey,
    float MinSimilarity,
    float MinConfidence);

public record FacematchResponse(
    bool Success, string Message, float? Similarity = null, float? Confidence = null, long? ElapsedMilliseconds = null);

public record SelfieUploadRequest(string Base64, bool Overwrite = false);

public record SelfieExistsResponse(string Documento, bool Exists, bool FromCache);

public record SelfieResponse(bool Success, string Message, string? Bucket = null, string? Key = null);
