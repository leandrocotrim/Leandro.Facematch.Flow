using Leandro.Facematch.Api.Models;
using Leandro.Facematch.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Leandro.Facematch.Tests.Api;

public class SelfieServiceTests
{
    private const string Bucket = "bkt";
    private const string Key = "fotosBase/123.jpg";
    // JPEG magic bytes FF D8 FF E0 + padding
    private static readonly string Jpeg = Convert.ToBase64String([0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0]);
    private static readonly string Png = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0]);
    private static readonly string Text = Convert.ToBase64String("hello world, not an image"u8.ToArray());

    private readonly Mock<IS3ImageStore> _s3 = new();
    private readonly SelfieService _sut;

    public SelfieServiceTests()
    {
        var opt = Options.Create(new FacematchOptions { BucketName = Bucket, OldSelfiesFolder = "fotosBase" });
        _sut = new SelfieService(opt, _s3.Object, NullLogger<SelfieService>.Instance);
    }

    private void Exists(bool exists, bool useCache = false) =>
        _s3.Setup(s => s.ExistsAsync(Bucket, Key, It.IsAny<CancellationToken>(), useCache)).ReturnsAsync((exists, false));

    [Theory]
    [InlineData("12345678900", true)]
    [InlineData("abc.DEF_-1", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("a/b", false)]
    [InlineData("a b", false)]
    [InlineData("..", false)]
    [InlineData("a..b", false)]
    [InlineData("é", false)]
    public void IsValidDocumento(string? doc, bool expected) =>
        Assert.Equal(expected, SelfieService.IsValidDocumento(doc));

    [Fact]
    public void IsValidDocumento_rejects_over_64_chars() =>
        Assert.False(SelfieService.IsValidDocumento(new string('a', 65)));

    // ---- Register
    [Fact]
    public async Task Register_new_selfie_returns_201_and_uploads()
    {
        Exists(false);
        var (status, resp) = await _sut.RegisterAsync("123", new(Jpeg), default);

        Assert.Equal(201, status);
        Assert.True(resp.Success);
        Assert.Equal(Key, resp.Key);
        _s3.Verify(s => s.UploadBase64Async(Bucket, Key, Jpeg, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Register_accepts_png()
    {
        Exists(false);
        var (status, _) = await _sut.RegisterAsync("123", new(Png), default);
        Assert.Equal(201, status);
    }

    [Fact]
    public async Task Register_existing_without_overwrite_returns_409_and_does_not_upload()
    {
        Exists(true);
        var (status, resp) = await _sut.RegisterAsync("123", new(Jpeg, Overwrite: false), default);

        Assert.Equal(409, status);
        Assert.False(resp.Success);
        _s3.Verify(s => s.UploadBase64Async(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Register_existing_with_overwrite_returns_200_and_uploads()
    {
        Exists(true);
        var (status, resp) = await _sut.RegisterAsync("123", new(Jpeg, Overwrite: true), default);

        Assert.Equal(200, status);
        Assert.Contains("substitu", resp.Message);
        _s3.Verify(s => s.UploadBase64Async(Bucket, Key, Jpeg, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Register_checks_s3_directly_bypassing_cache()
    {
        Exists(false);
        await _sut.RegisterAsync("123", new(Jpeg), default);
        _s3.Verify(s => s.ExistsAsync(Bucket, Key, It.IsAny<CancellationToken>(), false), Times.Once);
        _s3.Verify(s => s.ExistsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), true), Times.Never);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a/b")]
    public async Task Register_invalid_documento_returns_400(string doc)
    {
        var (status, _) = await _sut.RegisterAsync(doc, new(Jpeg), default);
        Assert.Equal(400, status);
        _s3.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("@@@")]
    public async Task Register_invalid_base64_returns_400(string b64)
    {
        var (status, resp) = await _sut.RegisterAsync("123", new(b64), default);
        Assert.Equal(400, status);
        Assert.Contains("Base64", resp.Message);
        _s3.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_non_image_returns_400()
    {
        var (status, resp) = await _sut.RegisterAsync("123", new(Text), default);
        Assert.Equal(400, status);
        Assert.Contains("JPEG/PNG", resp.Message);
        _s3.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_over_5mb_returns_413()
    {
        var big = new byte[5 * 1024 * 1024 + 10];
        big[0] = 0xFF; big[1] = 0xD8; big[2] = 0xFF;
        var (status, _) = await _sut.RegisterAsync("123", new(Convert.ToBase64String(big)), default);
        Assert.Equal(413, status);
        _s3.VerifyNoOtherCalls();
    }

    // ---- Exists
    [Fact]
    public async Task Exists_uses_cache_by_default()
    {
        _s3.Setup(s => s.ExistsAsync(Bucket, Key, It.IsAny<CancellationToken>(), true)).ReturnsAsync((true, true));

        var (status, resp, _) = await _sut.ExistsAsync("123", noCache: false, default);

        Assert.Equal(200, status);
        Assert.True(resp!.Exists);
        Assert.True(resp.FromCache);
        Assert.Equal("123", resp.Documento);
    }

    [Fact]
    public async Task Exists_noCache_bypasses_cache()
    {
        _s3.Setup(s => s.ExistsAsync(Bucket, Key, It.IsAny<CancellationToken>(), false)).ReturnsAsync((false, false));

        var (status, resp, _) = await _sut.ExistsAsync("123", noCache: true, default);

        Assert.Equal(200, status);
        Assert.False(resp!.Exists);
        Assert.False(resp.FromCache);
    }

    [Fact]
    public async Task Exists_invalid_documento_returns_400()
    {
        var (status, resp, error) = await _sut.ExistsAsync("a/b", false, default);
        Assert.Equal(400, status);
        Assert.Null(resp);
        Assert.NotNull(error);
    }

    // ---- Remove
    [Fact]
    public async Task Remove_existing_deletes_and_returns_200()
    {
        Exists(true);
        var (status, resp) = await _sut.RemoveAsync("123", default);

        Assert.Equal(200, status);
        Assert.True(resp.Success);
        _s3.Verify(s => s.DeleteAsync(Bucket, Key, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Remove_missing_returns_404_and_does_not_delete()
    {
        Exists(false);
        var (status, _) = await _sut.RemoveAsync("123", default);

        Assert.Equal(404, status);
        _s3.Verify(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Remove_invalid_documento_returns_400()
    {
        var (status, _) = await _sut.RemoveAsync("../x", default);
        Assert.Equal(400, status);
        _s3.VerifyNoOtherCalls();
    }
}
