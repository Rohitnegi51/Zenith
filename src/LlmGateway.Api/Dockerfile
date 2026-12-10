# ---- Stage 1: build (has the full .NET SDK) ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project files first: Docker caches the restore, so packages download again only when a .csproj changes.
COPY src/LlmGateway.Domain/LlmGateway.Domain.csproj src/LlmGateway.Domain/
COPY src/LlmGateway.Application/LlmGateway.Application.csproj src/LlmGateway.Application/
COPY src/LlmGateway.Infrastructure/LlmGateway.Infrastructure.csproj src/LlmGateway.Infrastructure/
COPY src/LlmGateway.Api/LlmGateway.Api.csproj src/LlmGateway.Api/
RUN dotnet restore src/LlmGateway.Api/LlmGateway.Api.csproj

COPY src/ src/
RUN dotnet publish src/LlmGateway.Api/LlmGateway.Api.csproj -c Release -o /app --no-restore

# ---- Stage 2: run (only the ASP.NET Core runtime, much smaller) ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .

# appsettings.json listens on localhost, which inside a container means "only the container itself".
ENV Urls=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "LlmGateway.Api.dll"]
