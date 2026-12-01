using McpToolkit;
using ModelContextProtocol.Protocol;
using Serilog;
using Serilog.Events;
using System.Reflection;
using System.Threading.RateLimiting;
using WordPressMcpHttp;
using WordPressMcpHttp.Endpoints;
using WordPressMcpHttp.Middleware;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;

var strLogLevel = configuration.GetValue<string>("Logging:LogLevel:Default");
var enumLogEventLevel = Enum.TryParse<LogEventLevel>(strLogLevel, true, out var parsedLogEventLevel)
    ? parsedLogEventLevel
    : LogEventLevel.Information;
builder.Host.UseSerilog((context, loggerConfiguration) =>
    loggerConfiguration
        .MinimumLevel.Is(enumLogEventLevel)
        .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
        .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
        .WriteTo.Console(enumLogEventLevel)
        .WriteTo.File("logs/log.txt",
            enumLogEventLevel,
            rollingInterval: RollingInterval.Day));

builder.Services.Configure<WordPressOptions>(configuration.GetSection("WordPress"));
// Sem credenciais na seção "WordPress", aceita as variáveis de ambiente WORDPRESS_URL, WORDPRESS_USER e
// WORDPRESS_APP_PASSWORD — permite subir o servidor só com variáveis, sem appsettings.
builder.Services.PostConfigure<WordPressOptions>(options =>
{
    if (string.IsNullOrWhiteSpace(options.Url))
        options.Url = configuration["WORDPRESS_URL"] ?? string.Empty;
    if (string.IsNullOrWhiteSpace(options.User))
        options.User = configuration["WORDPRESS_USER"] ?? string.Empty;
    if (string.IsNullOrWhiteSpace(options.ApplicationPassword))
        options.ApplicationPassword = configuration["WORDPRESS_APP_PASSWORD"] ?? string.Empty;
});
// Chaves MCP autorizadas (primeiro valor do header x-api-key) — lista vazia rejeita
// todas as chamadas a /mcp e /api-key.
builder.Services.Configure<McpAuthOptions>(configuration.GetSection("McpAuth"));
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IRequestContext, HttpRequestContext>();

builder.Services.AddHttpClient(WordPressClient.HttpClientName, client =>
    client.Timeout = TimeSpan.FromSeconds(Math.Max(configuration.GetValue("WordPress:TimeoutSeconds", 60), 1)));
builder.Services.AddSingleton<WordPressClient>();
builder.Services.AddSingleton<WordPressPermissions>();

// Limite por IP. Tem de ser o GlobalLimiter, e não RequireRateLimiting no endpoint: os UseWhen de
// autenticação rodam antes do roteamento, então uma política por endpoint só seria avaliada depois do 401.
var mcpPermits = configuration.GetValue("RateLimit:McpPermitsPerMinute", 300);
var apiKeyPermits = configuration.GetValue("RateLimit:ApiKeyPermitsPerMinute", 10);
builder.Services.AddRateLimiter(rateLimiter =>
{
    rateLimiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    rateLimiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "desconhecido";

        if (context.Request.Path.StartsWithSegments("/api-key"))
            return RateLimitPartition.GetFixedWindowLimiter($"api-key:{ip}", _ => new FixedWindowRateLimiterOptions
            { PermitLimit = apiKeyPermits, Window = TimeSpan.FromMinutes(1) });

        if (context.Request.Path.StartsWithSegments("/mcp"))
            return RateLimitPartition.GetFixedWindowLimiter($"mcp:{ip}", _ => new FixedWindowRateLimiterOptions
            { PermitLimit = mcpPermits, Window = TimeSpan.FromMinutes(1) });

        return RateLimitPartition.GetNoLimiter("sem-limite");
    });
});

// As tools e as instruções seguem as capacidades do usuário WordPress das credenciais: o agente só vê o que o
// usuário consegue fazer (ex.: um Editor não vê usuários, configurações, plugins nem temas) e, se chamar uma
// tool oculta, recebe a explicação sem a requisição chegar ao WordPress.
builder.Services
    .AddMcpServer()
    .WithHttpTransport(transport => transport.ConfigureSessionOptions = async (httpContext, options, ct) =>
    {
        var user = await httpContext.RequestServices.GetRequiredService<WordPressPermissions>().GetAsync(ct);
        if (user is not null)
            options.ServerInstructions = ToolPermissions.BuildInstructions(user);
    })
    .WithTools<WordPressTools>()
    .WithRequestFilters(filters => filters
        .AddListToolsFilter(next => async (context, ct) =>
        {
            var result = await next(context, ct);
            var user = await context.Services!.GetRequiredService<WordPressPermissions>().GetAsync(ct);
            if (user is not null)
                result.Tools = result.Tools.Where(t => ToolPermissions.IsAllowed(t.Name, user.Capabilities)).ToList();
            return result;
        })
        .AddCallToolFilter(next => async (context, ct) =>
        {
            var tool = context.Params?.Name;
            var user = await context.Services!.GetRequiredService<WordPressPermissions>().GetAsync(ct);
            if (user is null || ToolPermissions.IsAllowed(tool, user.Capabilities))
                return await next(context, ct);

            var registered = context.Server.ServerOptions.ToolCollection?.Select(t => t.ProtocolTool.Name) ?? [];
            var (available, _) = ToolPermissions.SplitTools(registered, user.Capabilities);
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = ToolPermissions.BuildDeniedMessage(tool!, user, available) }]
            };
        }));

var app = builder.Build();

if (!configuration.GetSection("McpAuth:ApiKeys").GetChildren().Any(k => !string.IsNullOrEmpty(k.Value)))
    app.Logger.LogWarning("Nenhuma chave em McpAuth:ApiKeys — todas as chamadas a /mcp e /api-key serão rejeitadas (401).");

if (!app.Environment.IsDevelopment())
    app.UseHttpsRedirection();

app.UseSerilogRequestLogging();

// Página da raiz (wwwroot/index.html) para gerar/decodificar a API Key pelos endpoints /api-key.
app.UseDefaultFiles();
app.UseStaticFiles();

// Antes dos UseWhen de autenticação, para o 429 vir antes do 401.
app.UseRateLimiter();

app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/mcp"),
    appBuilder => appBuilder
        .UseMiddleware<McpTrafficLoggingMiddleware>()
        .UseMiddleware<McpApiKeyMiddleware>(McpKeyFormat.Encoded));

// /api-key também exige x-api-key, mas com a chave MCP em texto puro. Sem o middleware de tráfego,
// para a Application Password do corpo não ir para o log.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/api-key"),
    appBuilder => appBuilder.UseMiddleware<McpApiKeyMiddleware>(McpKeyFormat.Raw));

app.MapApiKeyEndpoints();
app.MapMcp("/mcp");

// Liveness para container/orquestrador — aberto, fora dos prefixos protegidos. Também informa a versão
// (<Version> do .csproj), exibida na página de geração da key.
var appVersion = (typeof(Program).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "")
    .Split('+')[0];
app.MapGet("/health", () => Results.Ok(new { status = "ok", version = appVersion }));

app.Run();
