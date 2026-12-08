using System.Net.Http.Json;

namespace RecipeBox;

/// <summary>Estimates calories for a recipe's ingredients with the Contoso Nutrition service.</summary>
public sealed class NutritionClient
{
{{apiKey}}
    private readonly HttpClient _http;

    public NutritionClient()
    {
{{httpClient}}
    }

    /// <summary>Calories per serving, or null when the service key isn't set up.</summary>
    public async Task<int?> GetCaloriesAsync(IEnumerable<string> ingredients)
    {
{{keyLine}}
        if (string.IsNullOrEmpty(key)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Post, "v2/estimate") { Content = JsonContent.Create(new { ingredients }) };
        request.Headers.Add("X-Api-Key", key);
        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var estimate = await response.Content.ReadFromJsonAsync<Estimate>();
        return estimate?.Calories;
    }
{{keyMethod}}

    private sealed record Estimate(int Calories);
}
