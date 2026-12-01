FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY WordPressMcpHttp.slnx .
COPY src/Backend/McpToolkit/McpToolkit.csproj src/Backend/McpToolkit/
COPY src/Backend/GeraApiKey/GeraApiKey.csproj src/Backend/GeraApiKey/
COPY src/Backend/WordPressMcpHttp/WordPressMcpHttp.csproj src/Backend/WordPressMcpHttp/
RUN dotnet restore src/Backend/WordPressMcpHttp/WordPressMcpHttp.csproj

COPY src/ src/
RUN dotnet publish src/Backend/WordPressMcpHttp/WordPressMcpHttp.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

RUN useradd -m appuser \
    && chown -R appuser:appuser /app
USER appuser

COPY --from=build /app .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "WordPressMcpHttp.dll"]

## docker build -t filipefk/wordpress-mcp:1.1.0 -t filipefk/wordpress-mcp:latest .
## docker push filipefk/wordpress-mcp:1.1.0
## docker push filipefk/wordpress-mcp:latest
