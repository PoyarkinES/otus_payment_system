using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Otus.PaymentSystem.AspNetCore;
using Otus.PaymentSystem.AspNetCore.Middleware;
using Otus.PaymentSystem.Gateway.Host.Endpoints;
using Otus.PaymentSystem.Gateway.Host.Middleware;
using Otus.PaymentSystem.Gateway.Host.Security;
using Otus.PaymentSystem.Gateway.Host.Swagger;
using Serilog;
using Serilog.Formatting.Compact;
using System;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Text;
using System.Threading.RateLimiting;
using Otus.PaymentSystem.AspNetCore.Problems;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .WriteTo.Console(new CompactJsonFormatter()));

// Единый ProblemDetails: в Development detail содержит текст исключения.
builder.Services.AddApiProblems(options =>
    options.IncludeExceptionDetails = builder.Environment.IsDevelopment());

// Swagger/OpenAPI: контракт BFF как артефакт (openapi/gateway.v1.json).
// Флаг — как у Identity: CI экспортирует спеку в Production.
var swaggerEnabled = builder.Configuration.GetValue("Swagger:Enabled", builder.Environment.IsDevelopment());

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Otus Payment System — Gateway/BFF API",
        Version = "v1",
        Description = "Единая точка входа для клиента: BFF-агрегаты /bff/* и проксирование /api/identity/**."
    });

    // Строгий контракт BFF: различать string и string? в OpenAPI-спеке.
    // SupportNonNullableReferenceTypes помечает nullable свойства флагом "nullable": true,
    // а SchemaFilter заполняет массив "required" для non-nullable свойств.
    options.SupportNonNullableReferenceTypes();
    options.SchemaFilter<RequireNonNullablePropertiesSchemaFilter>();

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "JWT access token: Authorization: Bearer {token}"
    });
    options.OperationFilter<SecurityRequirementOperationFilter>();

    // Публичный адрес — сам Gateway: клиент не должен знать внутренние порты сервисов.
    options.AddServer(new OpenApiServer
    {
        Url = "http://localhost:8080",
        Description = "Gateway (edge)"
    });
});

JwtOptions jwt = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()
                                               ?? throw new InvalidOperationException("Секция Jwt не настроена.");

if (string.IsNullOrWhiteSpace(jwt.JwksUri))
{
    throw new InvalidOperationException(
        "Jwt:JwksUri не настроен. Gateway проверяет подпись по публичному ключу Identity.");
}

builder.Services.AddSingleton(serviceProvider => new JwksKeyStore(
    new HttpClient { Timeout = TimeSpan.FromSeconds(5) },
    jwt.JwksUri,
    serviceProvider.GetRequiredService<ILogger<JwksKeyStore>>()));

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<JwksKeyStore>((options, keyStore) =>
    {
        // Gateway проверяет токен локально и не ходит в Identity на каждый запрос.
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeyResolver = (_, _, _, _) => keyStore.Keys,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            ValidAlgorithms = ["RS256"]
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = async context =>
            {
                const string bearerPrefix = "Bearer ";
                string authorization = context.Request.Headers.Authorization.ToString();
                if (!authorization.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase))
                    return;

                string token = authorization[bearerPrefix.Length..].Trim();
                var handler = new JwtSecurityTokenHandler();
                if (!handler.CanReadToken(token))
                    return;

                try
                {
                    string? kid = handler.ReadJwtToken(token).Header.Kid;
                    await keyStore.RefreshIfNeededAsync(kid, context.HttpContext.RequestAborted);
                }
                catch (ArgumentException)
                {
                }
                catch (SecurityTokenException)
                {
                }
            }
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("authenticated", policy => policy.RequireAuthenticatedUser());
});

// Rate limiting на краю: по ADR 0001 он живёт в Gateway, а не в сервисах.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Перебор паролей: 5 попыток в минуту с одного IP.
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    // Долбёжка refresh: 30 в минуту с одного IP.
    options.AddPolicy("refresh", context => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    // BFF-группа: /bff/health анонимный и на каждый запрос ходит в Identity.
    // 60 в минуту на IP: healthcheck контейнера — 6 в минуту, запас десятикратный.
    options.AddPolicy("bff", context => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 60,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    options.OnRejected = async (context, ct) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
            context.HttpContext.Response.Headers.RetryAfter =
                ((int)retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);

        await ApiProblems.WriteAsync(
            context.HttpContext,
            StatusCodes.Status429TooManyRequests,
            "Слишком много попыток. Повторите позже.");
    };
});

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
                         ?? ["http://localhost:5173"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
        policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithExposedHeaders(CorrelationIdMiddleware.HeaderName));
});

// Адреса BFF-клиентов берём из кластеров прокси, чтобы внутренние вызовы
// не расходились с YARP-маршрутизацией.
string identityAddress = builder.Configuration["ReverseProxy:Clusters:identity:Destinations:primary:Address"]
                         ?? "http://localhost:5100/";

builder.Services.AddHttpClient(BffEndpoints.IdentityClientName, client =>
{
    client.BaseAddress = new Uri(identityAddress, UriKind.Absolute);
    // Health не должен ждать: если Identity тормозит, ответ "degraded" полезнее, чем таймаут клиента.
    client.Timeout = TimeSpan.FromSeconds(3);
});

string walletsAddress = builder.Configuration["ReverseProxy:Clusters:wallets:Destinations:primary:Address"]
                        ?? "http://localhost:5200/";

builder.Services.AddHttpClient(BffEndpoints.WalletsClientName, client =>
{
    client.BaseAddress = new Uri(walletsAddress, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(5);
});

string paymentsAddress = builder.Configuration["ReverseProxy:Clusters:payments:Destinations:primary:Address"]
                         ?? "http://localhost:5301/";

builder.Services.AddHttpClient(BffEndpoints.PaymentsClientName, client =>
{
    client.BaseAddress = new Uri(paymentsAddress, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(5);
});

WebApplication app = builder.Build();

// Порядок: correlation -> логи -> 500 -> пустые 4xx/5xx -> CORS -> auth -> X-User-Id -> authorization.
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<UnhandledExceptionMiddleware>();
app.UseMiddleware<EmptyResponseProblemMiddleware>();
app.UseCors("Frontend");

if (swaggerEnabled)
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseMiddleware<UserIdHeaderMiddleware>();
app.UseAuthorization();

// Health-check самого Gateway. Агрегированный health и /bff/me — в BffEndpoints (#49).
app.MapGet("/health", () => Results.Ok(new
{
    status = "ok",
    service = "gateway"
})).AllowAnonymous();

app.MapBffEndpoints();

app.UseRateLimiter();
app.MapReverseProxy();

if (!await app.Services.GetRequiredService<JwksKeyStore>().RefreshAsync())
    Log.Warning("JWKS недоступен при старте Gateway: {Uri}", jwt.JwksUri);

try
{
    app.Run();
}
finally
{
    Log.CloseAndFlush();
}

/// <summary>Нужен для интеграционных тестов через WebApplicationFactory.</summary>
public partial class Program
{
    
}
