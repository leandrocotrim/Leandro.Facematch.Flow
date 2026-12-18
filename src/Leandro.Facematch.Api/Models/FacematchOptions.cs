namespace Leandro.Facematch.Api.Models;

public class FacematchOptions
{
    public string BucketName { get; set; } = "";
    public string OldSelfiesFolder { get; set; } = "fotosBase";
    public string ComparisonFolder { get; set; } = "fotosComparar";
    public float MinSimilarity { get; set; } = 90;
    public float MinConfidence { get; set; } = 90;
}

public class ApiGatewayOptions
{
    public string BaseUrl { get; set; } = "";
    public string RekognitionPath { get; set; } = "/rekognition";
}

public class RedisOptions
{
    /// <summary>Vazio => cache em memória local (sem Redis).</summary>
    public string ConnectionString { get; set; } = "";
    public string InstanceName { get; set; } = "leandro-facematch:";
    public int ExistsTtlSeconds { get; set; } = 3600;
    public int NotFoundTtlSeconds { get; set; } = 60;
}
