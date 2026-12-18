using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.TestUtilities;
using Amazon.Runtime;
using Amazon.S3;
using Leandro.Facematch.Lambda;
using Leandro.Facematch.LocalGateway;

// Simula API Gateway (POST /rekognition) + Lambda local, executando o código REAL da Lambda.
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var mode = (builder.Configuration["REKOGNITION_MODE"] ?? "fake").ToLowerInvariant();

Function function;
if (mode == "aws")
{
    function = new Function(); // AmazonRekognitionClient real (credenciais/região do ambiente)
}
else
{
    var serviceUrl = builder.Configuration["S3_SERVICE_URL"] ?? "http://localhost:9090";
    var s3 = new AmazonS3Client(
        new BasicAWSCredentials(builder.Configuration["S3_ACCESS_KEY"] ?? "test",
                                builder.Configuration["S3_SECRET_KEY"] ?? "test"),
        new AmazonS3Config { ServiceURL = serviceUrl, ForcePathStyle = true });
    function = new Function(new FakeRekognition(s3));
}

app.Logger.LogInformation("LocalGateway em modo Rekognition = {Mode}", mode);

app.MapGet("/health", () => Results.Ok(new { status = "ok", rekognition = mode }));

app.MapPost("/rekognition", async (HttpRequest http) =>
{
    using var reader = new StreamReader(http.Body);
    var body = await reader.ReadToEndAsync();

    var response = await function.FunctionHandler(new APIGatewayProxyRequest { Body = body }, new TestLambdaContext());
    return Results.Content(response.Body, "application/json", statusCode: response.StatusCode);
});

app.Run();
