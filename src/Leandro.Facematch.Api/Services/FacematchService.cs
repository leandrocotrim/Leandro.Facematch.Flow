using Leandro.Facematch.Api.Models;
using Microsoft.Extensions.Options;

namespace Leandro.Facematch.Api.Services;

public interface IFacematchService
{
    Task<(int StatusCode, FacematchResponse Response)> CompareAsync(FacematchCompareRequest request, CancellationToken ct);
}

/// <summary>
/// Monta o request (modo misto Base64/S3), valida existência no bucket, opcionalmente sobe Base64
/// para o S3 e repassa ao API Gateway. Sem regras de fornecedor.
/// </summary>
public class FacematchService(
    IOptions<FacematchOptions> options,
    IS3ImageStore s3,
    IApiGatewayClient gateway,
    ILogger<FacematchService> logger) : IFacematchService
{
    private readonly FacematchOptions _opt = options.Value;

    public async Task<(int, FacematchResponse)> CompareAsync(FacematchCompareRequest req, CancellationToken ct)
    {
        var source = Normalize(req.Source);
        var target = Normalize(req.Target);

        if (req.Documento is not null && !SelfieService.IsValidDocumento(req.Documento))
            return Fail(400, "Documento inválido.");

        // Atalho: documento sem source => selfie antiga no bucket padrão.
        if (source is null && !string.IsNullOrWhiteSpace(req.Documento))
            source = new ImageInput(null, _opt.BucketName, $"{_opt.OldSelfiesFolder}/{req.Documento}.jpg");

        if (source is null) return Fail(400, "Informe Source (base64 ou bucket/key) ou Documento.");
        if (target is null) return Fail(400, "Informe Target (base64 ou bucket/key).");

        try
        {
            if (!IsValidBase64(source.Base64) || !IsValidBase64(target.Base64))
                return Fail(400, "Base64 inválido.");

            if (req.UploadBase64ToS3)
            {
                source = await UploadIfBase64Async(source, "source", req.Documento, ct);
                target = await UploadIfBase64Async(target, "target", req.Documento, ct);
            }

            // Confere se os objetos referenciados existem no bucket antes de chamar o gateway.
            foreach (var (name, img) in new[] { ("Source", source), ("Target", target) })
            {
                if (img.Base64 is not null) continue;
                var (found, _) = await s3.ExistsAsync(img.BucketName!, img.ImageKey!, ct);
                if (!found)
                    return Fail(404, $"{name}: objeto não encontrado em s3://{img.BucketName}/{img.ImageKey}.");
            }

            var gatewayRequest = new GatewayRequest(
                source.Base64, target.Base64,
                source.BucketName, target.BucketName,
                source.ImageKey, target.ImageKey,
                req.MinSimilarity ?? _opt.MinSimilarity,
                req.MinConfidence ?? _opt.MinConfidence);

            logger.LogInformation("Gateway start (source={Src}, target={Tgt})", Mode(source), Mode(target));
            var response = await gateway.PostRekognitionAsync(gatewayRequest, ct);
            logger.LogInformation("Gateway end: success={Success}", response.Success);

            return (200, response);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Erro no facematch");
            return Fail(500, "Erro ao processar facematch: " + ex.Message);
        }
    }

    private async Task<ImageInput> UploadIfBase64Async(ImageInput img, string side, string? documento, CancellationToken ct)
    {
        if (img.Base64 is null) return img;
        var key = $"{_opt.ComparisonFolder}/{(string.IsNullOrWhiteSpace(documento) ? Guid.NewGuid().ToString("N") : documento)}-{side}.jpg";
        await s3.UploadBase64Async(_opt.BucketName, key, img.Base64, ct);
        return new ImageInput(null, _opt.BucketName, key);
    }

    // Lado válido: Base64, ou bucket+key. Bucket vazio com key usa bucket padrão.
    private ImageInput? Normalize(ImageInput? img)
    {
        if (img is null) return null;
        if (!string.IsNullOrWhiteSpace(img.Base64)) return new ImageInput(img.Base64, null, null);
        if (string.IsNullOrWhiteSpace(img.ImageKey)) return null;
        return new ImageInput(null, string.IsNullOrWhiteSpace(img.BucketName) ? _opt.BucketName : img.BucketName, img.ImageKey);
    }

    private static bool IsValidBase64(string? b64) =>
        b64 is null || Convert.TryFromBase64String(b64, new byte[(b64.Length * 3 / 4) + 4], out _);

    private static string Mode(ImageInput i) => i.Base64 is not null ? "base64" : "s3";

    private static (int, FacematchResponse) Fail(int status, string msg) => (status, new FacematchResponse(false, msg));
}
