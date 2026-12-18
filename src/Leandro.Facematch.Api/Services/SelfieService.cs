using System.Text.RegularExpressions;
using Leandro.Facematch.Api.Models;
using Microsoft.Extensions.Options;

namespace Leandro.Facematch.Api.Services;

public interface ISelfieService
{
    Task<(int StatusCode, SelfieResponse Response)> RegisterAsync(string documento, SelfieUploadRequest request, CancellationToken ct);
    Task<(int StatusCode, SelfieExistsResponse? Response, string? Error)> ExistsAsync(string documento, bool noCache, CancellationToken ct);
    Task<(int StatusCode, SelfieResponse Response)> RemoveAsync(string documento, CancellationToken ct);
}

public partial class SelfieService(
    IOptions<FacematchOptions> options,
    IS3ImageStore s3,
    ILogger<SelfieService> logger) : ISelfieService
{
    private const int MaxBytes = 5 * 1024 * 1024; // limite Rekognition p/ bytes
    private readonly FacematchOptions _opt = options.Value;

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex DocumentoRegex();

    public static bool IsValidDocumento(string? documento) =>
        documento is not null && DocumentoRegex().IsMatch(documento) && !documento.Contains("..");

    public string KeyFor(string documento) => $"{_opt.OldSelfiesFolder}/{documento}.jpg";

    public async Task<(int, SelfieResponse)> RegisterAsync(string documento, SelfieUploadRequest request, CancellationToken ct)
    {
        if (!IsValidDocumento(documento)) return (400, new SelfieResponse(false, "Documento inválido."));

        var buffer = new byte[(request.Base64?.Length ?? 0) * 3 / 4 + 4];
        if (string.IsNullOrWhiteSpace(request.Base64) ||
            !Convert.TryFromBase64String(request.Base64, buffer, out var written))
            return (400, new SelfieResponse(false, "Base64 inválido."));

        if (written > MaxBytes) return (413, new SelfieResponse(false, "Imagem maior que 5 MB."));
        if (!LooksLikeImage(buffer.AsSpan(0, written)))
            return (400, new SelfieResponse(false, "Arquivo não parece JPEG/PNG."));

        var key = KeyFor(documento);

        // Checagem autoritativa (ignora cache) para não sobrescrever sem querer.
        var (exists, _) = await s3.ExistsAsync(_opt.BucketName, key, ct, useCache: false);
        if (exists && !request.Overwrite)
            return (409, new SelfieResponse(false, "Selfie já cadastrada. Use overwrite=true para substituir.", _opt.BucketName, key));

        await s3.UploadBase64Async(_opt.BucketName, key, request.Base64, ct);
        logger.LogInformation("Selfie cadastrada: {Documento} (overwrite={Overwrite})", documento, exists);
        return (exists ? 200 : 201, new SelfieResponse(true, exists ? "Selfie substituída." : "Selfie cadastrada.", _opt.BucketName, key));
    }

    public async Task<(int, SelfieExistsResponse?, string?)> ExistsAsync(string documento, bool noCache, CancellationToken ct)
    {
        if (!IsValidDocumento(documento)) return (400, null, "Documento inválido.");
        var (exists, fromCache) = await s3.ExistsAsync(_opt.BucketName, KeyFor(documento), ct, useCache: !noCache);
        return (200, new SelfieExistsResponse(documento, exists, fromCache), null);
    }

    public async Task<(int, SelfieResponse)> RemoveAsync(string documento, CancellationToken ct)
    {
        if (!IsValidDocumento(documento)) return (400, new SelfieResponse(false, "Documento inválido."));

        var key = KeyFor(documento);
        var (exists, _) = await s3.ExistsAsync(_opt.BucketName, key, ct, useCache: false);
        if (!exists) return (404, new SelfieResponse(false, "Selfie não encontrada.", _opt.BucketName, key));

        await s3.DeleteAsync(_opt.BucketName, key, ct);
        return (200, new SelfieResponse(true, "Selfie removida.", _opt.BucketName, key));
    }

    private static bool LooksLikeImage(ReadOnlySpan<byte> b) =>
        b.Length > 8 &&
        ((b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) ||                       // JPEG
         (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47));        // PNG
}
