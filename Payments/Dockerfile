# syntax=docker/dockerfile:1
# Сборка Payments Host. Контекст — корень репозитория.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props NuGet.config ./

COPY Payments/src/Otus.PaymentSystem.Payments.Domain/Otus.PaymentSystem.Payments.Domain.csproj Payments/src/Otus.PaymentSystem.Payments.Domain/
COPY Payments/src/Otus.PaymentSystem.Payments.Application/Otus.PaymentSystem.Payments.Application.csproj Payments/src/Otus.PaymentSystem.Payments.Application/
COPY Payments/src/Otus.PaymentSystem.Payments.Infrastructure/Otus.PaymentSystem.Payments.Infrastructure.csproj Payments/src/Otus.PaymentSystem.Payments.Infrastructure/
COPY Payments/src/Otus.PaymentSystem.Payments.Host/Otus.PaymentSystem.Payments.Host.csproj Payments/src/Otus.PaymentSystem.Payments.Host/

ARG NUGET_USERNAME=PoyarkinES

RUN --mount=type=secret,id=github_token \
    export NuGetPackageSourceCredentials_github="Username=${NUGET_USERNAME};Password=$(cat /run/secrets/github_token);ValidAuthenticationTypes=Basic" \
    && dotnet restore Payments/src/Otus.PaymentSystem.Payments.Host/Otus.PaymentSystem.Payments.Host.csproj \
        --configfile NuGet.config \
    && unset NuGetPackageSourceCredentials_github

COPY Payments/src/ Payments/src/

RUN dotnet publish Payments/src/Otus.PaymentSystem.Payments.Host/Otus.PaymentSystem.Payments.Host.csproj \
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

ENTRYPOINT ["dotnet", "Otus.PaymentSystem.Payments.Host.dll"]
