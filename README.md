# WordPress MCP (HTTP)

Servidor [MCP](https://modelcontextprotocol.io) em .NET 10 que permite a um assistente de IA (Claude Code, Claude Web etc.) ler e gerenciar um site WordPress pela REST API, usando Application Password.

## Recursos

- Tools para posts, páginas e tipos customizados, mídia, categorias, tags, comentários, usuários, configurações, plugins e temas.
- `list_abilities` e `run_ability`: descobrem e executam as abilities da Abilities API (WordPress 6.9+) que os plugins registram; liberadas a qualquer usuário, pois o WordPress aplica a permissão de cada ability.
- `wp_rest_request`: chamada genérica a qualquer rota `/wp-json/...` (WooCommerce, ACF, Yoast...).
- Multi-site: as credenciais do WordPress vão dentro da API key (`x-api-key`); cada cliente aponta para o seu site.
- Tela para gerar/decodificar a key e testar a conexão.

## Executar

```powershell
dotnet run --project src/Backend/WordPressMcpHttp
```

- Tela de API key: http://localhost:5465/
- Endpoint MCP: http://localhost:5465/mcp
- Health: http://localhost:5465/health

Antes, cadastre ao menos uma chave MCP em `McpAuth:ApiKeys` (appsettings ou variável `McpAuth__ApiKeys__0`); lista vazia rejeita tudo (401).

## Application Password

No WordPress: *Usuários → Perfil → Senhas de aplicativo*. O site precisa de HTTPS (exceto ambiente local) e a REST API acessível. O MCP age com as permissões desse usuário.

## API Key

O header `x-api-key` carrega `[chave MCP, URL, usuário, Application Password]` embaralhados pelo `GeraApiKey` (ofuscação, não criptografia — trate como segredo). Gere pela tela, na raiz do servidor:

![Página Gerador de API Key, com o passo 1 pedindo a chave MCP e o passo 2 com as abas Gerar key e Decodificar key e os campos do WordPress](docs/gerador-api-key.png)

Ou pelos endpoints:

| Endpoint | Corpo | Resposta |
|---|---|---|
| `POST /api-key/generate` | `{mcpApiKey, wordPressUrl, wordPressUser, applicationPassword}` | `{apiKey}` |
| `POST /api-key/decode` | `{apiKey}` | campos da key |
| `POST /api-key/test-connection` | `{wordPressUrl, wordPressUser, applicationPassword}` | usuário autenticado |

Esses endpoints exigem `x-api-key` com a chave MCP em texto puro.

```powershell
claude mcp add --transport http wordpress http://localhost:5465/mcp --header "x-api-key: <key gerada>"
```

## Tools

| Tool | Descrição |
|---|---|
| `site_info`, `get_current_user` | Informações do site e do usuário das credenciais |
| `list_posts`, `get_post`, `create_post`, `update_post`, `delete_post` | Posts, páginas (`post_type="pages"`) e tipos customizados |
| `list_media`, `get_media`, `upload_media`, `update_media`, `delete_media` | Biblioteca de mídia (upload por URL ou Base64) |
| `list_categories`, `create_category`, `list_tags`, `create_tag` | Taxonomias |
| `list_comments`, `create_comment`, `update_comment`, `delete_comment` | Comentários e moderação |
| `list_users`, `get_user` | Usuários |
| `get_settings`, `update_settings`, `list_plugins`, `list_themes` | Administração (exige administrador) |
| `list_abilities`, `run_ability` | Abilities da Abilities API (`wp-abilities/v1`) |
| `wp_rest_request` | Qualquer rota da REST API |

Listas retornam `{total, totalPages, items}`. `create_post` cria como rascunho; exclusões vão para a lixeira, salvo `force=true`.

`run_ability` recebe o nome da ability (`namespace/nome`) e a entrada em `input_json`. O método HTTP sai das anotações da ability, como o WordPress exige: `readonly` usa GET (entrada na query, no formato `input[chave]=valor`), destrutiva e idempotente usa DELETE, e as demais usam POST com `{"input": ...}` no corpo.

### Tools por capacidade do usuário

O servidor lê as capacidades reais do usuário das credenciais (`wp/v2/users/me?context=edit`, que qualquer usuário pode consultar sobre si mesmo) e:

- **filtra o `tools/list`**: o agente só vê as tools que o usuário consegue usar;
- **envia instruções da sessão** dizendo quem é o usuário, o papel e as áreas permitidas e proibidas, para o agente explicar a limitação em vez de só falhar;
- **bloqueia a chamada de uma tool oculta** com uma mensagem explicativa, sem a requisição chegar ao WordPress;
- inclui `availableTools`/`unavailableTools` na resposta de `get_current_user`.

| Tools | Capacidade exigida |
|---|---|
| `site_info`, `get_current_user` | nenhuma |
| `list_posts`, `get_post`, `create_post`, `update_post`, `list_categories`, `list_tags` | `edit_posts` |
| `delete_post` | `delete_posts` |
| tools de mídia | `upload_files` |
| `create_category`, `create_tag` | `manage_categories` |
| `list_comments`, `update_comment`, `delete_comment` | `moderate_comments` |
| `create_comment` | `read` |
| `list_abilities`, `run_ability` | `read` (o WordPress ainda checa a permissão de cada ability) |
| `list_users`, `get_user` | `list_users` |
| `get_settings`, `update_settings`, `wp_rest_request` | `manage_options` |
| `list_plugins` | `activate_plugins` |
| `list_themes` | `switch_themes` |

Com isso, é possível criar no WordPress usuários com papéis restritos (ex.: um *Editor* só para postagens) e gerar uma API Key para cada um. As capacidades ficam em cache por 5 minutos. Se não for possível lê-las (credenciais inválidas, site fora do ar ou endpoint de usuários bloqueado por plugin), nada é filtrado e o erro real aparece na chamada da tool.

## Configuração

```json
{
  "McpAuth": { "ApiKeys": [] },
  "RateLimit": { "McpPermitsPerMinute": 300, "ApiKeyPermitsPerMinute": 10 },
  "WordPress": { "Url": "", "User": "", "ApplicationPassword": "", "TimeoutSeconds": 60 }
}
```

A seção `WordPress` (ou `WORDPRESS_URL`, `WORDPRESS_USER`, `WORDPRESS_APP_PASSWORD`) é o site padrão, usado quando a key não traz credenciais.
