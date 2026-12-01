using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace McpToolkit;

public sealed record UserPermissions(string Name, string[] Roles, HashSet<string> Capabilities);

// Lê as capacidades reais do usuário das credenciais (wp/v2/users/me?context=edit — todo usuário pode ler
// o próprio perfil) e as guarda em cache por alguns minutos. A chave do cache é um hash que inclui a senha,
// então trocar a Application Password invalida o cache sem a senha ficar em memória em texto puro.
public sealed class WordPressPermissions(WordPressClient wp, ILogger<WordPressPermissions> logger)
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, (DateTimeOffset Expires, UserPermissions Value)> _cache = new();

    // Devolve null quando não dá para ler as capacidades (credenciais ausentes/inválidas, site fora do ar):
    // nesse caso nada é filtrado e o erro real aparece na chamada da tool.
    public async Task<UserPermissions?> GetAsync(CancellationToken ct)
    {
        WordPressCredentials credentials;
        try
        {
            credentials = wp.ResolveCredentials();
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        var key = CacheKey(credentials);
        var now = DateTimeOffset.UtcNow;
        if (_cache.TryGetValue(key, out var cached) && cached.Expires > now)
            return cached.Value;

        try
        {
            var response = await wp.SendAsync(credentials, HttpMethod.Get, "wp/v2/users/me",
                new Dictionary<string, string?> { ["context"] = "edit" }, null, ct);
            if (response.Data is not JsonObject user)
                return null;

            var permissions = Parse(user);
            _cache[key] = (now + CacheDuration, permissions);
            if (_cache.Count > 1000)
                foreach (var expired in _cache.Where(e => e.Value.Expires <= now).Select(e => e.Key).ToList())
                    _cache.TryRemove(expired, out _);
            return permissions;
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning("Não foi possível ler as capacidades do usuário WordPress em {Site}: {Erro}",
                credentials.BaseUrl, ex.Message);
            return null;
        }
    }

    public static UserPermissions Parse(JsonObject user)
    {
        var capabilities = new HashSet<string>(StringComparer.Ordinal);
        if (user["capabilities"] is JsonObject caps)
            foreach (var (capabilitieName, value) in caps)
                if (value is JsonValue v && v.TryGetValue<bool>(out var granted) && granted)
                    capabilities.Add(capabilitieName);

        var roles = user["roles"] is JsonArray array
            ? array.Select(r => r?.ToString()).Where(r => !string.IsNullOrEmpty(r)).Select(r => r!).ToArray()
            : [];
        var name = user["name"]?.ToString() ?? user["slug"]?.ToString() ?? "desconhecido";
        return new UserPermissions(name, roles, capabilities);
    }

    private static string CacheKey(WordPressCredentials credentials) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{credentials.BaseUrl}\n{credentials.User}\n{credentials.ApplicationPassword}")));
}
