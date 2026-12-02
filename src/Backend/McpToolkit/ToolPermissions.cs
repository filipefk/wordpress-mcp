namespace McpToolkit;

// Capacidades do WordPress exigidas por cada tool (basta ter uma delas). Tools fora do mapa ficam sempre
// disponíveis. Usado para esconder do agente as tools que o usuário das credenciais não consegue usar.
public static class ToolPermissions
{
    private sealed record Area(string Name, string[] Capabilities, string[] Tools);

    private static readonly Area[] Areas =
    [
        new("posts e páginas (listar, ler, criar, editar)", ["edit_posts"], ["list_posts", "get_post", "create_post", "update_post"]),
        new("exclusão de posts e páginas", ["delete_posts"], ["delete_post"]),
        new("biblioteca de mídia", ["upload_files"], ["list_media", "get_media", "upload_media", "update_media", "delete_media"]),
        new("consulta de categorias e tags", ["edit_posts"], ["list_categories", "list_tags"]),
        new("criação de categorias e tags", ["manage_categories"], ["create_category", "create_tag"]),
        new("moderação de comentários", ["moderate_comments"], ["list_comments", "update_comment", "delete_comment"]),
        new("criação de comentários", ["read"], ["create_comment"]),
        new("usuários do site", ["list_users"], ["list_users", "get_user"]),
        new("configurações do site", ["manage_options"], ["get_settings", "update_settings"]),
        new("plugins", ["activate_plugins"], ["list_plugins"]),
        new("temas", ["switch_themes"], ["list_themes"]),
        // O WordPress aplica a permissão de cada ability (permission_callback) ao executá-la.
        new("abilities da Abilities API (listar e executar; cada ability tem a própria permissão)", ["read"], ["list_abilities", "run_ability"]),
        new("requisições REST genéricas (wp_rest_request)", ["manage_options"], ["wp_rest_request"])
    ];

    private static readonly Dictionary<string, string[]> RequiredByTool = Areas
        .SelectMany(a => a.Tools.Select(t => (Tool: t, a.Capabilities)))
        .ToDictionary(x => x.Tool, x => x.Capabilities, StringComparer.Ordinal);

    public static IReadOnlyCollection<string> KnownTools => RequiredByTool.Keys;

    public static bool IsAllowed(string? tool, ISet<string> capabilities) =>
        tool is null
        || !RequiredByTool.TryGetValue(tool, out var required)
        || required.Any(capabilities.Contains);

    public static string[] RequiredCapabilities(string tool) =>
        RequiredByTool.TryGetValue(tool, out var required) ? required : [];

    public static (string[] Allowed, string[] Denied) SplitAreas(ISet<string> capabilities) =>
        (Areas.Where(a => a.Capabilities.Any(capabilities.Contains)).Select(a => a.Name).ToArray(),
         Areas.Where(a => !a.Capabilities.Any(capabilities.Contains)).Select(a => a.Name).ToArray());

    public static (string[] Available, string[] Unavailable) SplitTools(IEnumerable<string> tools, ISet<string> capabilities)
    {
        var list = tools.ToArray();
        return (list.Where(t => IsAllowed(t, capabilities)).ToArray(),
                list.Where(t => !IsAllowed(t, capabilities)).ToArray());
    }

    public static string BuildInstructions(UserPermissions user)
    {
        var (allowed, denied) = SplitAreas(user.Capabilities);
        var roles = user.Roles.Length == 0 ? "sem papel" : $"papel {string.Join(", ", user.Roles)}";
        var text = $"Servidor MCP do WordPress conectado como o usuário '{user.Name}' ({roles}). " +
                   "As ferramentas listadas já estão filtradas pelas capacidades desse usuário no WordPress.";
        if (allowed.Length > 0)
            text += $" Você pode atuar em: {string.Join("; ", allowed)}.";
        if (denied.Length > 0)
            text += $" Este usuário NÃO tem permissão para: {string.Join("; ", denied)} — essas ferramentas não estão " +
                    "disponíveis; se o usuário pedir algo nessas áreas, explique que a conta configurada no MCP não tem " +
                    "essa permissão no WordPress, em vez de tentar outra ferramenta.";
        return text;
    }

    public static string BuildDeniedMessage(string tool, UserPermissions user, IEnumerable<string> availableTools)
    {
        var roles = user.Roles.Length == 0 ? "sem papel" : $"papel {string.Join(", ", user.Roles)}";
        return $"A ferramenta '{tool}' não está disponível para o usuário '{user.Name}' ({roles}): exige a capacidade " +
               $"'{string.Join("' ou '", RequiredCapabilities(tool))}' no WordPress. Ferramentas disponíveis para este " +
               $"usuário: {string.Join(", ", availableTools)}.";
    }
}
