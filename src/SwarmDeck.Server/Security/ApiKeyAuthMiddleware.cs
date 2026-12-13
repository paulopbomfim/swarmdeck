using System.Security.Cryptography;
using System.Text;

namespace SwarmDeck.Server.Security;

public sealed class ApiKeyAuthOptions
{
    public string? ApiKey { get; init; }
    public bool IsEnabled => !string.IsNullOrWhiteSpace(ApiKey);
}

public sealed class ApiKeyAuthMiddleware(RequestDelegate next, ApiKeyAuthOptions options)
{
    private readonly byte[]? _expectedBytes = string.IsNullOrWhiteSpace(options.ApiKey)
        ? null
        : Encoding.UTF8.GetBytes(options.ApiKey.Trim());

    public async Task InvokeAsync(HttpContext context)
    {
        if (_expectedBytes is null)
        {
            await next(context);
            return;
        }

        // Allow CORS preflight and public /health probe (never exposes board data or key)
        if (HttpMethods.IsOptions(context.Request.Method) ||
            context.Request.Path.Equals("/health", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        var provided = ExtractProvidedToken(context.Request);
        if (string.IsNullOrWhiteSpace(provided) || !FixedTimeEquals(provided, _expectedBytes))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer realm=\"SwarmDeck\"";
            await context.Response.WriteAsJsonAsync(new
            {
                error = "unauthorized",
                message = "API Key inválida ou ausente. Envie 'Authorization: Bearer <SWARMDECK_API_KEY>' ou 'X-Api-Key'."
            });
            return;
        }

        await next(context);
    }

    private static string? ExtractProvidedToken(HttpRequest request)
    {
        if (request.Headers.TryGetValue("Authorization", out var authValues))
        {
            var auth = authValues.ToString();
            if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                return auth["Bearer ".Length..].Trim();
            }
        }

        if (request.Headers.TryGetValue("X-Api-Key", out var apiKeyValues))
        {
            var key = apiKeyValues.ToString().Trim();
            if (!string.IsNullOrEmpty(key))
            {
                return key;
            }
        }

        // SignalR WebSocket handshakes pass access_token in query string
        if (request.Query.TryGetValue("access_token", out var queryToken))
        {
            var token = queryToken.ToString().Trim();
            if (!string.IsNullOrEmpty(token))
            {
                return token;
            }
        }

        return null;
    }

    private static bool FixedTimeEquals(string provided, byte[] expectedBytes)
    {
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        return providedBytes.Length == expectedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }
}
