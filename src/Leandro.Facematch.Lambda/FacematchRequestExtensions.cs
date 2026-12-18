using Leandro.Facematch.Lambda.RequestResponse;

namespace Leandro.Facematch.Lambda;

public static class FacematchRequestExtensions
{
    public static (bool IsValid, string? ErrorMessage) Validar(this FacematchRequest? request)
    {
        if (request == null)
            return (false, "Requisição inválida ou malformada.");

        if (string.IsNullOrWhiteSpace(request.SourceImageBase64) &&
            (string.IsNullOrWhiteSpace(request.SourceBucketName) || string.IsNullOrWhiteSpace(request.SourceImageKey)))
            return (false, "Para a imagem de origem, informe a imagem Base64 ou bucket e key S3.");

        if (string.IsNullOrWhiteSpace(request.TargetImageBase64) &&
            (string.IsNullOrWhiteSpace(request.TargetBucketName) || string.IsNullOrWhiteSpace(request.TargetImageKey)))
            return (false, "Para a imagem de destino, informe a imagem Base64 ou bucket e key S3.");

        if (request.MinSimilarity <= 70)
            return (false, "MinSimilarity deve ser maior que 70.");

        if (request.MinConfidence <= 70)
            return (false, "MinConfidence deve ser maior que 70.");

        return (true, null);
    }
}
