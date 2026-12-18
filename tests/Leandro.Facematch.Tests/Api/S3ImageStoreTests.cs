using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Leandro.Facematch.Api.Models;
using Leandro.Facematch.Api.Services;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Leandro.Facematch.Tests.Api;

public class S3ImageStoreTests
{
    private readonly Mock<IAmazonS3> _s3 = new();
    private readonly IDistributedCache _cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
    private readonly S3ImageStore _sut;

    public S3ImageStoreTests() => _sut = Build(_cache);

    private S3ImageStore Build(IDistributedCache cache) =>
        new(_s3.Object, cache,
            Options.Create(new RedisOptions { ExistsTtlSeconds = 3600, NotFoundTtlSeconds = 60 }),
            NullLogger<S3ImageStore>.Instance);

    private void S3Has() =>
        _s3.Setup(s => s.GetObjectMetadataAsync("b", "k", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetObjectMetadataResponse());

    private void S3Missing() =>
        _s3.Setup(s => s.GetObjectMetadataAsync("b", "k", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception("nf") { StatusCode = HttpStatusCode.NotFound });

    private void VerifyS3Heads(Times t) =>
        _s3.Verify(s => s.GetObjectMetadataAsync("b", "k", It.IsAny<CancellationToken>()), t);

    [Fact]
    public async Task Exists_miss_hits_s3_then_caches_positive()
    {
        S3Has();
        var first = await _sut.ExistsAsync("b", "k", default);
        var second = await _sut.ExistsAsync("b", "k", default);

        Assert.Equal((true, false), first);
        Assert.Equal((true, true), second);
        VerifyS3Heads(Times.Once());
    }

    [Fact]
    public async Task Exists_404_returns_false_and_caches_negative()
    {
        S3Missing();
        var first = await _sut.ExistsAsync("b", "k", default);
        var second = await _sut.ExistsAsync("b", "k", default);

        Assert.Equal((false, false), first);
        Assert.Equal((false, true), second);
        VerifyS3Heads(Times.Once());
    }

    [Fact]
    public async Task Exists_non_404_error_propagates_and_is_not_cached()
    {
        _s3.Setup(s => s.GetObjectMetadataAsync("b", "k", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception("denied") { StatusCode = HttpStatusCode.Forbidden });

        await Assert.ThrowsAsync<AmazonS3Exception>(() => _sut.ExistsAsync("b", "k", default));
        Assert.Null(await _cache.GetStringAsync("exists:b/k"));
    }

    [Fact]
    public async Task Exists_without_cache_always_hits_s3_and_refreshes_cache()
    {
        S3Missing();
        await _sut.ExistsAsync("b", "k", default);          // cache = 0
        S3Has();
        var direct = await _sut.ExistsAsync("b", "k", default, useCache: false);
        var cached = await _sut.ExistsAsync("b", "k", default);

        Assert.Equal((true, false), direct);
        Assert.Equal((true, true), cached);
    }

    [Fact]
    public async Task Upload_puts_object_and_sets_cache_to_exists()
    {
        PutObjectRequest? put = null;
        _s3.Setup(s => s.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()))
            .Callback<PutObjectRequest, CancellationToken>((r, _) => put = r)
            .ReturnsAsync(new PutObjectResponse());

        await _sut.UploadBase64Async("b", "k", "QUJD", default);

        Assert.Equal("b", put!.BucketName);
        Assert.Equal("k", put.Key);
        Assert.Equal("image/jpeg", put.ContentType);
        Assert.Equal("1", await _cache.GetStringAsync("exists:b/k"));
        Assert.Equal((true, true), await _sut.ExistsAsync("b", "k", default));
        VerifyS3Heads(Times.Never());
    }

    [Fact]
    public async Task Delete_removes_object_and_sets_cache_to_not_exists()
    {
        S3Has();
        await _sut.ExistsAsync("b", "k", default);           // cache = 1
        _s3.Setup(s => s.DeleteObjectAsync("b", "k", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DeleteObjectResponse());

        await _sut.DeleteAsync("b", "k", default);

        _s3.Verify(s => s.DeleteObjectAsync("b", "k", It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal((false, true), await _sut.ExistsAsync("b", "k", default));
    }

    [Fact]
    public async Task Cache_failure_falls_back_to_s3_without_throwing()
    {
        var broken = new Mock<IDistributedCache>();
        broken.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("redis down"));
        broken.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DistributedCacheEntryOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("redis down"));
        S3Has();

        var result = await Build(broken.Object).ExistsAsync("b", "k", default);

        Assert.Equal((true, false), result);
    }

    [Fact]
    public async Task Positive_and_negative_use_different_ttls()
    {
        var cache = new Mock<IDistributedCache>();
        var ttls = new List<TimeSpan?>();
        cache.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((byte[]?)null);
        cache.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DistributedCacheEntryOptions>(), It.IsAny<CancellationToken>()))
            .Callback<string, byte[], DistributedCacheEntryOptions, CancellationToken>((_, _, o, _) => ttls.Add(o.AbsoluteExpirationRelativeToNow))
            .Returns(Task.CompletedTask);
        var sut = Build(cache.Object);

        S3Has();
        await sut.ExistsAsync("b", "k", default);
        S3Missing();
        await sut.ExistsAsync("b", "k", default, useCache: false);

        Assert.Equal(2, ttls.Count);
        Assert.Equal(TimeSpan.FromSeconds(3600), ttls[0]);
        Assert.Equal(TimeSpan.FromSeconds(60), ttls[1]);
    }
}
