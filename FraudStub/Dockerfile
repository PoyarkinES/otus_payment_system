# syntax=docker/dockerfile:1
# Сборка заглушки Fraud. Контекст — корень репозитория.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY FraudStub/FraudStub.csproj FraudStub/
RUN dotnet restore FraudStub/FraudStub.csproj

COPY FraudStub/ FraudStub/
RUN dotnet publish FraudStub/FraudStub.csproj \
    --configuration Release --no-restore --output /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

# curl нужен healthcheck'у compose: в aspnet-образе его нет.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app ./

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "FraudStub.dll"]
