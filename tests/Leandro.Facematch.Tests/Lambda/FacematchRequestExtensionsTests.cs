using Leandro.Facematch.Lambda;
using Leandro.Facematch.Lambda.RequestResponse;

namespace Leandro.Facematch.Tests.Lambda;

public class FacematchRequestExtensionsTests
{
    private static FacematchRequest Valid() => new()
    {
        SourceImageBase64 = "QUJD",
        TargetImageBase64 = "QUJD",
        MinSimilarity = 90,
        MinConfidence = 90
    };

    [Fact]
    public void Null_request_is_invalid()
    {
        var (ok, msg) = ((FacematchRequest?)null).Validar();
        Assert.False(ok);
        Assert.Contains("inválida", msg);
    }

    [Fact]
    public void Base64_both_sides_is_valid() => Assert.True(Valid().Validar().IsValid);

    [Fact]
    public void Bucket_both_sides_is_valid()
    {
        var r = new FacematchRequest
        {
            SourceBucketName = "b", SourceImageKey = "a.jpg",
            TargetBucketName = "b", TargetImageKey = "c.jpg",
            MinSimilarity = 90, MinConfidence = 90
        };
        Assert.True(r.Validar().IsValid);
    }

    [Fact]
    public void Mixed_bucket_source_and_base64_target_is_valid()
    {
        var r = Valid() with { SourceImageBase64 = null, SourceBucketName = "b", SourceImageKey = "a.jpg" };
        Assert.True(r.Validar().IsValid);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("b", null)]
    [InlineData(null, "k")]
    [InlineData(" ", " ")]
    public void Source_without_base64_needs_bucket_and_key(string? bucket, string? key)
    {
        var r = Valid() with { SourceImageBase64 = null, SourceBucketName = bucket, SourceImageKey = key };
        var (ok, msg) = r.Validar();
        Assert.False(ok);
        Assert.Contains("origem", msg);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("b", null)]
    [InlineData(null, "k")]
    public void Target_without_base64_needs_bucket_and_key(string? bucket, string? key)
    {
        var r = Valid() with { TargetImageBase64 = null, TargetBucketName = bucket, TargetImageKey = key };
        var (ok, msg) = r.Validar();
        Assert.False(ok);
        Assert.Contains("destino", msg);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70)]
    public void MinSimilarity_must_be_above_70(float value)
    {
        var (ok, msg) = (Valid() with { MinSimilarity = value }).Validar();
        Assert.False(ok);
        Assert.Contains("MinSimilarity", msg);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70)]
    public void MinConfidence_must_be_above_70(float value)
    {
        var (ok, msg) = (Valid() with { MinConfidence = value }).Validar();
        Assert.False(ok);
        Assert.Contains("MinConfidence", msg);
    }
}
