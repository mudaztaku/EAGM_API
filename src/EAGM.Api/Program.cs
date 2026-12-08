using System.Text;
using System.Text.Json.Serialization;
using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using EAGM.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi.Models;

// Code pages needed by ExcelDataReader for .xls files.
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

var builder = WebApplication.CreateBuilder(args);

// Machine-specific settings (real connection strings, API keys). Not committed to git.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

builder.Services.AddSingleton<IDbConnectionFactory, SqlConnectionFactory>();
builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<LoginParametersService>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<MeetingService>();

builder.Services.AddHttpClient("whereby", c =>
    c.BaseAddress = new Uri(builder.Configuration["Whereby:BaseUrl"] ?? "https://api.whereby.dev/"));

// Every endpoint needs a token from POST /api/auth/login unless it is marked [AllowAnonymous].
builder.Services
    .AddAuthentication(TokenAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, TokenAuthenticationHandler>(TokenAuthenticationHandler.SchemeName, null);
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder(TokenAuthenticationHandler.SchemeName).RequireAuthenticatedUser().Build())
    .AddPolicy(Policies.Admin, p => p.AddAuthenticationSchemes(TokenAuthenticationHandler.SchemeName).RequireAuthenticatedUser().RequireRole(Roles.Admin));

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "eAGM API", Version = "v1" });
    var scheme = new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        In = ParameterLocation.Header,
        Description = "The token returned by POST /api/auth/login.",
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" },
    };
    c.AddSecurityDefinition("Bearer", scheme);
    c.AddSecurityRequirement(new OpenApiSecurityRequirement { [scheme] = [] });
    c.CustomSchemaIds(t => t.FullName?.Replace("+", "."));
});

var app = builder.Build();

if (app.Configuration.GetValue("ApiTokens:CreateTableIfMissing", false))
    await EnsureApiTokensTableAsync(app.Services);

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment() || app.Configuration.GetValue("Swagger:Enabled", false))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapGet("/", () => Results.Redirect("/swagger")).AllowAnonymous().ExcludeFromDescription();

app.Run();

static async Task EnsureApiTokensTableAsync(IServiceProvider services)
{
    var db = services.GetRequiredService<IDbConnectionFactory>();
    await using var cn = await db.OpenEagmAsync();
    await cn.ExecuteAsync(ApiTokensSchema.Sql);
}

/// <summary>Same script as Sql/ApiTokens.sql.</summary>
internal static class ApiTokensSchema
{
    public const string Sql = """
        IF OBJECT_ID(N'dbo.ApiTokens', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.ApiTokens (
                Id       INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ApiTokens PRIMARY KEY,
                Username NVARCHAR(500) NOT NULL,
                Token    NVARCHAR(200) NOT NULL CONSTRAINT UQ_ApiTokens_Token UNIQUE
            );
            CREATE INDEX IX_ApiTokens_Username ON dbo.ApiTokens (Username);
        END
        """;
}
