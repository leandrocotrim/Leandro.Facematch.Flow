using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;
using Amazon.Rekognition;
using Amazon.Rekognition.Model;
using Leandro.Facematch.Lambda.RequestResponse;
using System.Diagnostics;
using System.Text.Json;

[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.SystemTextJson.DefaultLambdaJsonSerializer))]

namespace Leandro.Facematch.Lambda;

/// <summary>
/// Lambda atrás do API Gateway (POST /rekognition).
/// Compara duas faces com Rekognition. Cada imagem pode ser Base64 ou objeto S3 (modo misto).
/// </summary>
public class Function
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly IAmazonRekognition _rekognitionClient;

    public Function() : this(new AmazonRekognitionClient())
    {
    }

    public Function(IAmazonRekognition rekognitionClient)
    {
        _rekognitionClient = rekognitionClient;
    }

    public async Task<APIGatewayProxyResponse> FunctionHandler(
        APIGatewayProxyRequest apiRequest, ILambdaContext context)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var request = string.IsNullOrWhiteSpace(apiRequest.Body)
                ? null
                : JsonSerializer.Deserialize<FacematchRequest>(apiRequest.Body, JsonOptions);

            var (isValid, errorMessage) = request.Validar();
            if (!isValid)
                return CreateResponse(400, new FacematchResponse(false, errorMessage!, ElapsedMilliseconds: stopwatch.ElapsedMilliseconds));

            var (sourceImage, targetImage) = GetImages(request!);

            var faceCount = await GetFaceCount(sourceImage);
            switch (faceCount)
            {
                case 0:
                    return CreateResponse(422, new FacematchResponse(false,
                        "Nenhuma face encontrada na imagem de origem.", ElapsedMilliseconds: stopwatch.ElapsedMilliseconds));
                case > 1:
                    return CreateResponse(422, new FacematchResponse(false,
                        "Mais de uma face encontrada na imagem de origem.", ElapsedMilliseconds: stopwatch.ElapsedMilliseconds));
            }

            var faceMatch = await GetCompareFaceMatch(sourceImage, targetImage, request!.MinSimilarity);
            if (faceMatch is null)
                return CreateResponse(200, new FacematchResponse(false,
                    "Nenhuma face correspondente encontrada na imagem de destino.", ElapsedMilliseconds: stopwatch.ElapsedMilliseconds));

            return CreateResponse(200, new FacematchResponse(
                true, "", faceMatch.Similarity, faceMatch.Face.Confidence, stopwatch.ElapsedMilliseconds));
        }
        catch (Exception ex)
        {
            context.Logger.LogError($"Erro ao comparar imagens: {ex}");
            return CreateResponse(500, new FacematchResponse(false,
                "Erro interno ao comparar imagens. " + ex.Message, ElapsedMilliseconds: stopwatch.ElapsedMilliseconds));
        }
    }

    private static (Image sourceImage, Image targetImage) GetImages(FacematchRequest request)
    {
        var source = BuildImage(request.SourceImageBase64, request.SourceBucketName, request.SourceImageKey);
        var target = BuildImage(request.TargetImageBase64, request.TargetBucketName, request.TargetImageKey);
        return (source, target);
    }

    // Base64 tem prioridade; senão usa objeto S3.
    private static Image BuildImage(string? base64, string? bucket, string? key) =>
        string.IsNullOrWhiteSpace(base64)
            ? new Image { S3Object = new S3Object { Bucket = bucket, Name = key } }
            : new Image { Bytes = new MemoryStream(Convert.FromBase64String(base64)) };

    private async Task<int> GetFaceCount(Image image)
    {
        var sw = Stopwatch.StartNew();
        var response = await _rekognitionClient.DetectFacesAsync(new DetectFacesRequest
        {
            Image = image,
            Attributes = ["DEFAULT"]
        });
        Console.WriteLine($"DetectFaces took {sw.ElapsedMilliseconds} ms");
        return response.FaceDetails.Count;
    }

    private async Task<CompareFacesMatch?> GetCompareFaceMatch(Image source, Image target, float minSimilarity)
    {
        var sw = Stopwatch.StartNew();
        var response = await _rekognitionClient.CompareFacesAsync(new CompareFacesRequest
        {
            SourceImage = source,
            TargetImage = target,
            SimilarityThreshold = minSimilarity
        });
        Console.WriteLine($"CompareFaces took {sw.ElapsedMilliseconds} ms");
        return response.FaceMatches.Count > 0 ? response.FaceMatches[0] : null;
    }

    private static APIGatewayProxyResponse CreateResponse(int statusCode, FacematchResponse response) => new()
    {
        StatusCode = statusCode,
        Body = JsonSerializer.Serialize(response),
        Headers = new Dictionary<string, string> { { "Content-Type", "application/json" } }
    };
}
