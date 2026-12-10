# No project references, so one copy and one publish are enough.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY tools/LlmGateway.FakeProvider/ tools/LlmGateway.FakeProvider/
RUN dotnet publish tools/LlmGateway.FakeProvider/LlmGateway.FakeProvider.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV Urls=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "LlmGateway.FakeProvider.dll"]
