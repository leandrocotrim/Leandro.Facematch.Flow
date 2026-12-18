using System.Text.Json;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;
using Amazon.Rekognition;
using Amazon.Rekognition.Model;
using Leandro.Facematch.Lambda;
using Leandro.Facematch.Lambda.RequestResponse;
using Moq;

namespace Leandro.Facematch.Tests.Lambda;

public class FunctionTests
{
    private readonly Mock<IAmazonRekognition> _rek = new();
    private readonly Mock<ILambdaContext> _ctx = new();
    private readonly Function _sut;

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public FunctionTests()
    {
        _ctx.SetupGet(c => c.Logger).Returns(Mock.Of<ILambdaLogger>());
        _sut = new Function(_rek.Object);
    }

    private static APIGatewayProxyRequest Api(object body) =>
        new() { Body = JsonSerializer.Serialize(body) };

    private static object Base64Body(float sim = 90, float conf = 90) => new
    {
        SourceImageBase64 = "QUJD", TargetImageBase64 = "QUJD", MinSimilarity = sim, MinConfidence = conf
    };

    private void Faces(int count) =>
        _rek.Setup(r => r.DetectFacesAsync(It.IsAny<DetectFacesRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DetectFacesResponse { FaceDetails = Enumerable.Range(0, count).Select(_ => new FaceDetail()).ToList() });

    private void Matches(params CompareFacesMatch[] matches) =>
        _rek.Setup(r => r.CompareFacesAsync(It.IsAny<CompareFacesRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CompareFacesResponse { FaceMatches = matches.ToList() });

    private static FacematchResponse Parse(APIGatewayProxyResponse r) =>
        JsonSerializer.Deserialize<FacematchResponse>(r.Body, Json)!;

    [Fact]
    public async Task Empty_body_returns_400()
    {
        var r = await _sut.FunctionHandler(new APIGatewayProxyRequest { Body = "" }, _ctx.Object);
        Assert.Equal(400, r.StatusCode);
        Assert.False(Parse(r).Success);
    }

    [Fact]
    public async Task Invalid_request_returns_400_without_calling_rekognition()
    {
        var r = await _sut.FunctionHandler(Api(new { MinSimilarity = 90, MinConfidence = 90 }), _ctx.Object);
        Assert.Equal(400, r.StatusCode);
        _rek.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Zero_faces_returns_422()
    {
        Faces(0);
        var r = await _sut.FunctionHandler(Api(Base64Body()), _ctx.Object);
        Assert.Equal(422, r.StatusCode);
        Assert.Contains("Nenhuma face", Parse(r).Message);
        _rek.Verify(x => x.CompareFacesAsync(It.IsAny<CompareFacesRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Multiple_faces_returns_422()
    {
        Faces(2);
        var r = await _sut.FunctionHandler(Api(Base64Body()), _ctx.Object);
        Assert.Equal(422, r.StatusCode);
        Assert.Contains("Mais de uma face", Parse(r).Message);
    }

    [Fact]
    public async Task No_match_returns_200_with_success_false()
    {
        Faces(1);
        Matches();
        var r = await _sut.FunctionHandler(Api(Base64Body()), _ctx.Object);
        Assert.Equal(200, r.StatusCode);
        var body = Parse(r);
        Assert.False(body.Success);
        Assert.Contains("correspondente", body.Message);
    }

    [Fact]
    public async Task Match_returns_200_with_similarity_and_confidence()
    {
        Faces(1);
        Matches(new CompareFacesMatch { Similarity = 98.5f, Face = new ComparedFace { Confidence = 99.1f } });
        var r = await _sut.FunctionHandler(Api(Base64Body()), _ctx.Object);
        Assert.Equal(200, r.StatusCode);
        var body = Parse(r);
        Assert.True(body.Success);
        Assert.Equal(98.5f, body.Similarity);
        Assert.Equal(99.1f, body.Confidence);
        Assert.NotNull(body.ElapsedMilliseconds);
        Assert.Equal("application/json", r.Headers["Content-Type"]);
    }

    [Fact]
    public async Task Base64_sides_are_sent_as_bytes_and_min_similarity_as_threshold()
    {
        Faces(1);
        Matches(new CompareFacesMatch { Similarity = 95, Face = new ComparedFace { Confidence = 95 } });
        CompareFacesRequest? sent = null;
        _rek.Setup(r => r.CompareFacesAsync(It.IsAny<CompareFacesRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CompareFacesRequest, CancellationToken>((req, _) => sent = req)
            .ReturnsAsync(new CompareFacesResponse { FaceMatches = [] });

        await _sut.FunctionHandler(Api(Base64Body(sim: 92)), _ctx.Object);

        Assert.NotNull(sent);
        Assert.NotNull(sent!.SourceImage.Bytes);
        Assert.Null(sent.SourceImage.S3Object);
        Assert.NotNull(sent.TargetImage.Bytes);
        Assert.Equal(92f, sent.SimilarityThreshold);
    }

    [Fact]
    public async Task Mixed_mode_uses_s3_for_source_and_bytes_for_target()
    {
        Faces(1);
        CompareFacesRequest? sent = null;
        DetectFacesRequest? detected = null;
        _rek.Setup(r => r.DetectFacesAsync(It.IsAny<DetectFacesRequest>(), It.IsAny<CancellationToken>()))
            .Callback<DetectFacesRequest, CancellationToken>((req, _) => detected = req)
            .ReturnsAsync(new DetectFacesResponse { FaceDetails = [new FaceDetail()] });
        _rek.Setup(r => r.CompareFacesAsync(It.IsAny<CompareFacesRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CompareFacesRequest, CancellationToken>((req, _) => sent = req)
            .ReturnsAsync(new CompareFacesResponse { FaceMatches = [] });

        var body = new
        {
            SourceBucketName = "bkt", SourceImageKey = "fotosBase/1.jpg",
            TargetImageBase64 = "QUJD", MinSimilarity = 90, MinConfidence = 90
        };
        await _sut.FunctionHandler(Api(body), _ctx.Object);

        Assert.Equal("bkt", sent!.SourceImage.S3Object.Bucket);
        Assert.Equal("fotosBase/1.jpg", sent.SourceImage.S3Object.Name);
        Assert.Null(sent.SourceImage.Bytes);
        Assert.NotNull(sent.TargetImage.Bytes);
        Assert.Equal("bkt", detected!.Image.S3Object.Bucket);
    }

    [Fact]
    public async Task Base64_wins_when_sent_together_with_bucket()
    {
        Faces(1);
        CompareFacesRequest? sent = null;
        _rek.Setup(r => r.CompareFacesAsync(It.IsAny<CompareFacesRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CompareFacesRequest, CancellationToken>((req, _) => sent = req)
            .ReturnsAsync(new CompareFacesResponse { FaceMatches = [] });

        var body = new
        {
            SourceImageBase64 = "QUJD", SourceBucketName = "bkt", SourceImageKey = "k",
            TargetImageBase64 = "QUJD", MinSimilarity = 90, MinConfidence = 90
        };
        await _sut.FunctionHandler(Api(body), _ctx.Object);

        Assert.NotNull(sent!.SourceImage.Bytes);
        Assert.Null(sent.SourceImage.S3Object);
    }

    [Fact]
    public async Task Rekognition_exception_returns_500()
    {
        _rek.Setup(r => r.DetectFacesAsync(It.IsAny<DetectFacesRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        var r = await _sut.FunctionHandler(Api(Base64Body()), _ctx.Object);
        Assert.Equal(500, r.StatusCode);
        Assert.Contains("boom", Parse(r).Message);
    }

    [Fact]
    public async Task Invalid_base64_returns_500_from_conversion_error()
    {
        var body = new { SourceImageBase64 = "@@@", TargetImageBase64 = "QUJD", MinSimilarity = 90, MinConfidence = 90 };
        var r = await _sut.FunctionHandler(Api(body), _ctx.Object);
        Assert.Equal(500, r.StatusCode);
    }
}
