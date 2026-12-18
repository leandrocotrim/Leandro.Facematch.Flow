using Amazon.S3;
using Leandro.Facematch.Api.Models;
using Leandro.Facematch.Api.Services;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<FacematchOptions>(builder.Configuration.GetSection("Facematch"));
builder.Services.Configure<ApiGatewayOptions>(builder.Configuration.GetSection("ApiGateway"));

builder.Services.Configure<RedisOptions>(builder.Configuration.GetSection("Redis"));
var redisConn = builder.Configuration["Redis:ConnectionString"];
if (string.IsNullOrWhiteSpace(redisConn))
    builder.Services.AddDistributedMemoryCache();
else
    builder.Services.AddStackExchangeRedisCache(o =>
    {
        o.Configuration = redisConn + ",abortConnect=false,connectTimeout=2000,syncTimeout=2000";
        o.InstanceName = builder.Configuration["Redis:InstanceName"];
    });

var s3ServiceUrl = builder.Configuration["AWS:S3ServiceUrl"];
if (string.IsNullOrWhiteSpace(s3ServiceUrl))
{
    builder.Services.AddDefaultAWSOptions(builder.Configuration.GetAWSOptions());
    builder.Services.AddAWSService<IAmazonS3>();
}
else
{
    // S3 compatível (S3 mock) para rodar local/docker sem AWS.
    builder.Services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client(
        new Amazon.Runtime.BasicAWSCredentials(
            builder.Configuration["AWS:AccessKey"] ?? "test",
            builder.Configuration["AWS:SecretKey"] ?? "test"),
        new AmazonS3Config { ServiceURL = s3ServiceUrl, ForcePathStyle = true }));
}
builder.Services.AddSingleton<IS3ImageStore, S3ImageStore>();
builder.Services.AddHttpClient<IApiGatewayClient, ApiGatewayClient>((sp, http) =>
    http.BaseAddress = new Uri(sp.GetRequiredService<IOptions<ApiGatewayOptions>>().Value.BaseUrl));
builder.Services.AddScoped<IFacematchService, FacematchService>();
builder.Services.AddScoped<ISelfieService, SelfieService>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

app.UseExceptionHandler(errorApp => errorApp.Run(async ctx =>
{
    var ex = ctx.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    app.Logger.LogError(ex, "Erro não tratado");
    ctx.Response.StatusCode = 500;
    await ctx.Response.WriteAsJsonAsync(new FacematchResponse(false, "Erro interno: " + ex?.Message));
}));

app.UseSwagger();
app.UseSwaggerUI();

// Comparação.
app.MapPost("/api/facematch/compare", async (
        FacematchCompareRequest request, IFacematchService service, CancellationToken ct) =>
    {
        var (status, response) = await service.CompareAsync(request, ct);
        return Results.Json(response, statusCode: status);
    })
    .WithName("FacematchCompare")
    .WithSummary("Compara duas faces (Base64 e/ou S3) via API Gateway -> Lambda -> Rekognition.");

// Selfie base da pessoa ({OldSelfiesFolder}/{documento}.jpg).
var selfies = app.MapGroup("/api/selfies").WithTags("Selfies");

selfies.MapPut("/{documento}", async (
        string documento, SelfieUploadRequest body, ISelfieService svc, CancellationToken ct) =>
    {
        var (status, response) = await svc.RegisterAsync(documento, body, ct);
        return Results.Json(response, statusCode: status);
    })
    .WithSummary("Cadastra (ou substitui com overwrite=true) a selfie base da pessoa.");

selfies.MapGet("/{documento}/exists", async (
        string documento, bool? noCache, ISelfieService svc, CancellationToken ct) =>
    {
        var (status, response, error) = await svc.ExistsAsync(documento, noCache ?? false, ct);
        return response is null
            ? Results.Json(new SelfieResponse(false, error!), statusCode: status)
            : Results.Json(response, statusCode: status);
    })
    .WithSummary("Verifica se a pessoa tem selfie base (cache Redis; noCache=true força o S3).");

selfies.MapDelete("/{documento}", async (string documento, ISelfieService svc, CancellationToken ct) =>
    {
        var (status, response) = await svc.RemoveAsync(documento, ct);
        return Results.Json(response, statusCode: status);
    })
    .WithSummary("Remove a selfie base da pessoa do S3 e invalida o cache.");

app.Run();
