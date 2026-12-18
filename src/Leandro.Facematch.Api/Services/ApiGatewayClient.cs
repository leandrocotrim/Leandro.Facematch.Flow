using System.Text;
using System.Text.Json;
using Leandro.Facematch.Api.Models;
using Microsoft.Extensions.Options;

namespace Leandro.Facematch.Api.Services;

public interface IApiGatewayClient
{
    Task<FacematchResponse> PostRekognitionAsync(GatewayRequest request, CancellationToken ct);
}

/// <summary>POST {BaseUrl}/rekognition -> API Gateway -> Lambda.</summary>
public class ApiGatewayClient(HttpClient http, IOptions<ApiGatewayOptions> options) : IApiGatewayClient
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public async Task<FacematchResponse> PostRekognitionAsync(GatewayRequest request, CancellationToken ct)
    {
        var body = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(options.Value.RekognitionPath, body, ct);
        var text = await response.Content.ReadAsStringAsync(ct);

        try
        {
            return JsonSerializer.Deserialize<FacematchResponse>(text, Json)
                   ?? new FacematchResponse(false, $"Resposta vazia do gateway (HTTP {(int)response.StatusCode}).");
        }
        catch (JsonException)
        {
            return new FacematchResponse(false, $"Resposta inválida do gateway (HTTP {(int)response.StatusCode}): {text}");
        }
    }
}
