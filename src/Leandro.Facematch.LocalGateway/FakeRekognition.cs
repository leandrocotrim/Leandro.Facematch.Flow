using Amazon;
using Amazon.Runtime;
using Amazon.Rekognition;
using Amazon.Rekognition.Model;
using Amazon.S3;

namespace Leandro.Facematch.LocalGateway;

/// <summary>
/// Rekognition falso só para rodar local. Regras (determinísticas):
///  - DetectFaces: 1 face se a imagem for JPEG/PNG (magic bytes); 0 caso contrário.
///  - CompareFaces: bytes idênticos => similarity 99.9; diferentes => 55 (abaixo de qualquer threshold válido => sem match).
/// Não faz reconhecimento facial real. Para o Rekognition real use REKOGNITION_MODE=aws.
/// </summary>
public class FakeRekognition(IAmazonS3 s3)
    : AmazonRekognitionClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1)
{
    public override Task<DetectFacesResponse> DetectFacesAsync(
        DetectFacesRequest request, CancellationToken cancellationToken = default) => DetectAsync(request);

    public override Task<CompareFacesResponse> CompareFacesAsync(
        CompareFacesRequest request, CancellationToken cancellationToken = default) => CompareAsync(request);

    private async Task<DetectFacesResponse> DetectAsync(DetectFacesRequest req)
    {
        var bytes = await ReadAsync(req.Image);
        var count = IsImage(bytes) ? 1 : 0;
        return new DetectFacesResponse { FaceDetails = Enumerable.Range(0, count).Select(_ => new FaceDetail()).ToList() };
    }

    private async Task<CompareFacesResponse> CompareAsync(CompareFacesRequest req)
    {
        var src = await ReadAsync(req.SourceImage);
        var tgt = await ReadAsync(req.TargetImage);
        var similarity = src.AsSpan().SequenceEqual(tgt) ? 99.9f : 55f;

        var matches = similarity >= req.SimilarityThreshold
            ? new List<CompareFacesMatch> { new() { Similarity = similarity, Face = new ComparedFace { Confidence = 99.5f } } }
            : [];
        return new CompareFacesResponse { FaceMatches = matches };
    }

    private async Task<byte[]> ReadAsync(Image image)
    {
        if (image.Bytes is not null)
        {
            using var ms = new MemoryStream();
            image.Bytes.Position = 0;
            await image.Bytes.CopyToAsync(ms);
            return ms.ToArray();
        }

        using var obj = await s3.GetObjectAsync(image.S3Object.Bucket, image.S3Object.Name);
        using var buf = new MemoryStream();
        await obj.ResponseStream.CopyToAsync(buf);
        return buf.ToArray();
    }

    private static bool IsImage(byte[] b) =>
        b.Length > 8 &&
        ((b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) ||
         (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47));
}
