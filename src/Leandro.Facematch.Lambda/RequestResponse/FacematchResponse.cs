namespace Leandro.Facematch.Lambda.RequestResponse;

public record FacematchResponse(
    bool Success, string Message, float? Similarity = null, float? Confidence = null, long? ElapsedMilliseconds = null);
