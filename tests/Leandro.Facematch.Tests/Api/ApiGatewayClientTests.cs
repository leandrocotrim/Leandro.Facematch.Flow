using System.Net;
using System.Text.Json;
using Leandro.Facematch.Api.Models;
using Leandro.Facematch.Api.Services;
using Microsoft.Extensions.Options;

namespace Leandro.Facematch.Tests.Api;

public class ApiGatewayClientTests
{
    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private static (ApiGatewayClient, StubHandler) Build(HttpStatusCode status, string body)
    {
        var handler = new StubHandler(status, body);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://gw.test") };
        var client = new ApiGatewayClient(http, Options.Create(new ApiGatewayOptions { RekognitionPath = "/rekognition" }));
        return (client, handler);
    }

    private static readonly GatewayRequest Req = new("QUJD", null, null, "bkt", null, "k.jpg", 90, 91);

    [Fact]
    public async Task Posts_json_to_rekognition_path()
    {
        var (client, handler) = Build(HttpStatusCode.OK, """{"success":true,"message":"","similarity":99.5,"confidence":98.2,"elapsedMilliseconds":120}""");

        var resp = await client.PostRekognitionAsync(Req, default);

        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("https://gw.test/rekognition", handler.Request.RequestUri!.ToString());
        Assert.Equal("application/json", handler.Request.Content!.Headers.ContentType!.MediaType);

        using var doc = JsonDocument.Parse(handler.RequestBody!);
        Assert.Equal("QUJD", doc.RootElement.GetProperty("SourceImageBase64").GetString());
        Assert.Equal("k.jpg", doc.RootElement.GetProperty("TargetImageKey").GetString());
        Assert.Equal(90, doc.RootElement.GetProperty("MinSimilarity").GetSingle());

        Assert.True(resp.Success);
        Assert.Equal(99.5f, resp.Similarity);
        Assert.Equal(98.2f, resp.Confidence);
        Assert.Equal(120, resp.ElapsedMilliseconds);
    }

    [Fact]
    public async Task Deserializes_case_insensitively()
    {
        var (client, _) = Build(HttpStatusCode.OK, """{"Success":true,"Message":"ok"}""");
        var resp = await client.PostRekognitionAsync(Req, default);
        Assert.True(resp.Success);
        Assert.Equal("ok", resp.Message);
    }

    [Fact]
    public async Task Non_json_body_returns_failure_with_status_and_body()
    {
        var (client, _) = Build(HttpStatusCode.BadGateway, "<html>bad gateway</html>");
        var resp = await client.PostRekognitionAsync(Req, default);
        Assert.False(resp.Success);
        Assert.Contains("502", resp.Message);
        Assert.Contains("bad gateway", resp.Message);
    }

    [Fact]
    public async Task Null_json_returns_failure()
    {
        var (client, _) = Build(HttpStatusCode.OK, "null");
        var resp = await client.PostRekognitionAsync(Req, default);
        Assert.False(resp.Success);
        Assert.Contains("vazia", resp.Message);
    }

    [Fact]
    public async Task Lambda_422_body_is_passed_through()
    {
        var (client, _) = Build((HttpStatusCode)422, """{"success":false,"message":"Nenhuma face encontrada na imagem de origem."}""");
        var resp = await client.PostRekognitionAsync(Req, default);
        Assert.False(resp.Success);
        Assert.Contains("Nenhuma face", resp.Message);
    }
}
