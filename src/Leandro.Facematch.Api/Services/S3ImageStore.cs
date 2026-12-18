using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Leandro.Facematch.Api.Models;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;

namespace Leandro.Facematch.Api.Services;

public interface IS3ImageStore
{
    /// <param name="useCache">false => consulta o S3 direto (autoritativo) e atualiza o cache.</param>
    Task<(bool Exists, bool FromCache)> ExistsAsync(string bucket, string key, CancellationToken ct, bool useCache = true);
    Task UploadBase64Async(string bucket, string key, string base64, CancellationToken ct);
    Task DeleteAsync(string bucket, string key, CancellationToken ct);
}

/// <summary>S3 + cache Redis (IDistributedCache) de existência. Falha de cache nunca derruba a chamada.</summary>
public class S3ImageStore(
    IAmazonS3 s3,
    IDistributedCache cache,
    IOptions<RedisOptions> redisOptions,
    ILogger<S3ImageStore> logger) : IS3ImageStore
{
    private readonly RedisOptions _redis = redisOptions.Value;

    public async Task<(bool Exists, bool FromCache)> ExistsAsync(
        string bucket, string key, CancellationToken ct, bool useCache = true)
    {
        if (useCache)
        {
            var cached = await CacheGetAsync(bucket, key, ct);
            if (cached is not null) return (cached == "1", true);
        }

        bool exists;
        try
        {
            await s3.GetObjectMetadataAsync(bucket, key, ct);
            exists = true;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            exists = false;
        }

        await CacheSetAsync(bucket, key, exists, ct);
        return (exists, false);
    }

    public async Task UploadBase64Async(string bucket, string key, string base64, CancellationToken ct)
    {
        using var stream = new MemoryStream(Convert.FromBase64String(base64));
        await s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = bucket,
            Key = key,
            InputStream = stream,
            ContentType = "image/jpeg"
        }, ct);
        logger.LogInformation("Imagem enviada para {Bucket}/{Key}", bucket, key);
        await CacheSetAsync(bucket, key, true, ct);
    }

    public async Task DeleteAsync(string bucket, string key, CancellationToken ct)
    {
        await s3.DeleteObjectAsync(bucket, key, ct);
        logger.LogInformation("Imagem removida de {Bucket}/{Key}", bucket, key);
        await CacheSetAsync(bucket, key, false, ct);
    }

    private static string CacheKey(string bucket, string key) => $"exists:{bucket}/{key}";

    private async Task<string?> CacheGetAsync(string bucket, string key, CancellationToken ct)
    {
        try { return await cache.GetStringAsync(CacheKey(bucket, key), ct); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cache indisponível (get); usando S3.");
            return null;
        }
    }

    private async Task CacheSetAsync(string bucket, string key, bool exists, CancellationToken ct)
    {
        try
        {
            var ttl = TimeSpan.FromSeconds(exists ? _redis.ExistsTtlSeconds : _redis.NotFoundTtlSeconds);
            await cache.SetStringAsync(CacheKey(bucket, key), exists ? "1" : "0",
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cache indisponível (set).");
        }
    }
}
