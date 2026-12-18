using Leandro.Facematch.Api.Models;
using Leandro.Facematch.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Leandro.Facematch.Tests.Api;

public class FacematchServiceTests
{
    private const string Bucket = "bkt";
    private readonly Mock<IS3ImageStore> _s3 = new();
    private readonly Mock<IApiGatewayClient> _gw = new();
    private readonly FacematchService _sut;
    private GatewayRequest? _sent;

    public FacematchServiceTests()
    {
        var opt = Options.Create(new FacematchOptions
        {
            BucketName = Bucket, OldSelfiesFolder = "fotosBase", ComparisonFolder = "fotosComparar",
            MinSimilarity = 90, MinConfidence = 91
        });
        _s3.Setup(s => s.ExistsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync((true, false));
        _gw.Setup(g => g.PostRekognitionAsync(It.IsAny<GatewayRequest>(), It.IsAny<CancellationToken>()))
            .Callback<GatewayRequest, CancellationToken>((r, _) => _sent = r)
            .ReturnsAsync(new FacematchResponse(true, "", 99, 98));
        _sut = new FacematchService(opt, _s3.Object, _gw.Object, NullLogger<FacematchService>.Instance);
    }

    private static ImageInput B64(string v = "QUJD") => new(v, null, null);
    private static ImageInput Obj(string key, string? bucket = "bkt") => new(null, bucket, key);

    [Fact]
    public async Task Base64_x_base64_sends_both_as_base64_and_skips_s3()
    {
        var (status, resp) = await _sut.CompareAsync(new(B64("QUJD"), B64("REVG"), null), default);

        Assert.Equal(200, status);
        Assert.True(resp.Success);
        Assert.Equal("QUJD", _sent!.SourceImageBase64);
        Assert.Equal("REVG", _sent.TargetImageBase64);
        Assert.Null(_sent.SourceImageKey);
        Assert.Null(_sent.TargetImageKey);
        _s3.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Bucket_x_bucket_checks_both_objects()
    {
        var (status, _) = await _sut.CompareAsync(new(Obj("a.jpg"), Obj("b.jpg"), null), default);

        Assert.Equal(200, status);
        _s3.Verify(s => s.ExistsAsync(Bucket, "a.jpg", It.IsAny<CancellationToken>(), true), Times.Once);
        _s3.Verify(s => s.ExistsAsync(Bucket, "b.jpg", It.IsAny<CancellationToken>(), true), Times.Once);
        Assert.Equal("a.jpg", _sent!.SourceImageKey);
        Assert.Equal("b.jpg", _sent.TargetImageKey);
        Assert.Null(_sent.SourceImageBase64);
    }

    [Fact]
    public async Task Bucket_x_base64_checks_only_bucket_side()
    {
        await _sut.CompareAsync(new(Obj("a.jpg"), B64(), null), default);

        _s3.Verify(s => s.ExistsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()), Times.Once);
        Assert.Equal("a.jpg", _sent!.SourceImageKey);
        Assert.Equal("QUJD", _sent.TargetImageBase64);
    }

    [Fact]
    public async Task Base64_x_bucket_checks_only_bucket_side()
    {
        await _sut.CompareAsync(new(B64(), Obj("b.jpg"), null), default);

        _s3.Verify(s => s.ExistsAsync(Bucket, "b.jpg", It.IsAny<CancellationToken>(), true), Times.Once);
        Assert.Equal("QUJD", _sent!.SourceImageBase64);
        Assert.Equal("b.jpg", _sent.TargetImageKey);
    }

    [Fact]
    public async Task Documento_without_source_uses_old_selfie_key()
    {
        await _sut.CompareAsync(new(null, B64(), "123"), default);

        Assert.Equal("fotosBase/123.jpg", _sent!.SourceImageKey);
        Assert.Equal(Bucket, _sent.SourceBucketName);
        _s3.Verify(s => s.ExistsAsync(Bucket, "fotosBase/123.jpg", It.IsAny<CancellationToken>(), true), Times.Once);
    }

    [Fact]
    public async Task Explicit_source_wins_over_documento()
    {
        await _sut.CompareAsync(new(Obj("x.jpg"), B64(), "123"), default);
        Assert.Equal("x.jpg", _sent!.SourceImageKey);
    }

    [Fact]
    public async Task Missing_bucket_name_falls_back_to_default_bucket()
    {
        await _sut.CompareAsync(new(Obj("a.jpg", bucket: null), B64(), null), default);
        Assert.Equal(Bucket, _sent!.SourceBucketName);
    }

    [Fact]
    public async Task Base64_wins_over_bucket_on_same_side()
    {
        await _sut.CompareAsync(new(new ImageInput("QUJD", "bkt", "k"), B64(), null), default);
        Assert.Equal("QUJD", _sent!.SourceImageBase64);
        Assert.Null(_sent.SourceImageKey);
    }

    [Fact]
    public async Task No_source_and_no_documento_returns_400()
    {
        var (status, resp) = await _sut.CompareAsync(new(null, B64(), null), default);
        Assert.Equal(400, status);
        Assert.False(resp.Success);
        _gw.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task No_target_returns_400()
    {
        var (status, _) = await _sut.CompareAsync(new(B64(), null, null), default);
        Assert.Equal(400, status);
    }

    [Fact]
    public async Task Side_with_neither_base64_nor_key_is_treated_as_missing()
    {
        var (status, _) = await _sut.CompareAsync(new(new ImageInput(null, "bkt", null), B64(), null), default);
        Assert.Equal(400, status);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a/b")]
    [InlineData("a b")]
    public async Task Invalid_documento_returns_400(string doc)
    {
        var (status, resp) = await _sut.CompareAsync(new(null, B64(), doc), default);
        Assert.Equal(400, status);
        Assert.Contains("Documento", resp.Message);
    }

    [Fact]
    public async Task Invalid_base64_returns_400()
    {
        var (status, resp) = await _sut.CompareAsync(new(B64("@@@"), B64(), null), default);
        Assert.Equal(400, status);
        Assert.Contains("Base64", resp.Message);
        _gw.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Missing_s3_object_returns_404_without_calling_gateway()
    {
        _s3.Setup(s => s.ExistsAsync(Bucket, "gone.jpg", It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync((false, false));

        var (status, resp) = await _sut.CompareAsync(new(Obj("gone.jpg"), B64(), null), default);

        Assert.Equal(404, status);
        Assert.Contains("gone.jpg", resp.Message);
        _gw.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UploadBase64ToS3_uploads_base64_sides_and_sends_only_keys()
    {
        var (status, _) = await _sut.CompareAsync(new(Obj("a.jpg"), B64("REVG"), "123", UploadBase64ToS3: true), default);

        Assert.Equal(200, status);
        _s3.Verify(s => s.UploadBase64Async(Bucket, "fotosComparar/123-target.jpg", "REVG", It.IsAny<CancellationToken>()), Times.Once);
        _s3.Verify(s => s.UploadBase64Async(It.IsAny<string>(), It.IsAny<string>(), "QUJD", It.IsAny<CancellationToken>()), Times.Never);
        Assert.Null(_sent!.TargetImageBase64);
        Assert.Equal("fotosComparar/123-target.jpg", _sent.TargetImageKey);
        Assert.Equal("a.jpg", _sent.SourceImageKey);
    }

    [Fact]
    public async Task UploadBase64ToS3_without_documento_uses_guid_key()
    {
        string? key = null;
        _s3.Setup(s => s.UploadBase64Async(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, CancellationToken>((_, k, _, _) => key = k)
            .Returns(Task.CompletedTask);

        await _sut.CompareAsync(new(Obj("a.jpg"), B64(), null, UploadBase64ToS3: true), default);

        Assert.StartsWith("fotosComparar/", key);
        Assert.EndsWith("-target.jpg", key);
    }

    [Fact]
    public async Task Thresholds_default_from_options_and_can_be_overridden()
    {
        await _sut.CompareAsync(new(B64(), B64(), null), default);
        Assert.Equal(90f, _sent!.MinSimilarity);
        Assert.Equal(91f, _sent.MinConfidence);

        await _sut.CompareAsync(new(B64(), B64(), null, MinSimilarity: 80, MinConfidence: 85), default);
        Assert.Equal(80f, _sent!.MinSimilarity);
        Assert.Equal(85f, _sent.MinConfidence);
    }

    [Fact]
    public async Task Gateway_response_is_returned_as_is_with_status_200()
    {
        _gw.Setup(g => g.PostRekognitionAsync(It.IsAny<GatewayRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FacematchResponse(false, "Nenhuma face encontrada na imagem de origem."));

        var (status, resp) = await _sut.CompareAsync(new(B64(), B64(), null), default);

        Assert.Equal(200, status);
        Assert.False(resp.Success);
        Assert.Contains("Nenhuma face", resp.Message);
    }

    [Fact]
    public async Task Gateway_exception_returns_500()
    {
        _gw.Setup(g => g.PostRekognitionAsync(It.IsAny<GatewayRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("down"));

        var (status, resp) = await _sut.CompareAsync(new(B64(), B64(), null), default);

        Assert.Equal(500, status);
        Assert.Contains("down", resp.Message);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed()
    {
        _gw.Setup(g => g.PostRekognitionAsync(It.IsAny<GatewayRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => _sut.CompareAsync(new(B64(), B64(), null), default));
    }
}
