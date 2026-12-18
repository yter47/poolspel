using System.Text.RegularExpressions;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using PoolSpel.Api.Data;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Services;

const string SvenskaSpelBaseUrl = "https://api.spela.svenskaspel.se/draw/1/";
const string UserAgent = "PoolSpelApp/1.0 (educational project)";
const string AllowedOrigin = "http://localhost:4200";

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "PoolSpel API", Version = "v1" });
});

builder.Services.AddMemoryCache();

// PostgreSQL via EF Core
builder.Services.AddDbContext<PoolSpelDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

// HttpClients
builder.Services.AddHttpClient<SvenskaSpelClient>(client =>
{
    client.BaseAddress = new Uri(SvenskaSpelBaseUrl);
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
});

builder.Services.AddHttpClient<ApiFootballClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["ApiFootball:BaseUrl"] ?? "https://v3.football.api-sports.io/");
    client.Timeout = TimeSpan.FromSeconds(15);
    client.DefaultRequestHeaders.Add("x-rapidapi-key", builder.Configuration["ApiFootball:ApiKey"] ?? "");
    client.DefaultRequestHeaders.Add("x-rapidapi-host", "v3.football.api-sports.io");
});

// Claude via Anthropics officiella SDK (nyckel: Anthropic:ApiKey eller ANTHROPIC_API_KEY)
builder.Services.AddSingleton<ClaudeClient>();

// Existing services
builder.Services.AddScoped<IDrawService, DrawService>();
builder.Services.AddScoped<ISystemService, SystemService>();
builder.Services.AddScoped<IFootballStatsService, FootballStatsService>();
builder.Services.AddScoped<IAnalysisService, AnalysisService>();
builder.Services.AddSingleton<IPoissonService>(sp => new PoissonService(sp.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton<ISystemEvaluator, SystemEvaluator>();

// New DB-backed services
builder.Services.AddScoped<IRoundService, RoundService>();
builder.Services.AddScoped<ISavedSystemService, SavedSystemService>();
builder.Services.AddScoped<IOutcomeService, OutcomeService>();

// Komprimera API-svar och den byggda frontenden (viktigt på mobilnät)
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["application/manifest+json"]);
});

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(AllowedOrigin)
              .AllowAnyHeader()
              .AllowAnyMethod();
    });
});

var app = builder.Build();

// Apply EF Core migrations automatically on startup
using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<PoolSpelDbContext>();
    dbContext.Database.Migrate();
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// ---------------------------------------------------------------------------
// Färdigbyggd frontend (ng build) – en process för allt, och service workern fungerar.
// Saknas bygget svarar bara API:t; kör "ng build" (eller start.ps1 -App) först.
// ---------------------------------------------------------------------------
var frontendDist = Path.GetFullPath(Path.Combine(
    app.Environment.ContentRootPath,
    builder.Configuration["Frontend:DistPath"] ?? "../../frontend/dist/frontend/browser"));
Directory.CreateDirectory(frontendDist);
var frontendFiles = new PhysicalFileProvider(frontendDist);

var contentTypes = new FileExtensionContentTypeProvider();
contentTypes.Mappings[".webmanifest"] = "application/manifest+json";

// Filer med hash i namnet ändras aldrig och kan cachas länge; allt annat (index.html,
// ngsw-worker.js, ngsw.json, manifest, ikoner) måste kontrolleras varje gång.
var hashedFile = new Regex(@"-[A-Z0-9]{8}\.(js|css)$", RegexOptions.Compiled);
void SetCacheHeaders(StaticFileResponseContext ctx) =>
    ctx.Context.Response.Headers.CacheControl = hashedFile.IsMatch(ctx.File.Name)
        ? "public, max-age=31536000, immutable"
        : "no-cache";

app.UseResponseCompression();
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = frontendFiles });
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = frontendFiles,
    ContentTypeProvider = contentTypes,
    OnPrepareResponse = SetCacheHeaders,
});

app.UseCors();
app.UseAuthorization();
app.MapControllers();

// Angular-routes (/analysis, /system …) laddar index.html
app.MapFallbackToFile("index.html", new StaticFileOptions
{
    FileProvider = frontendFiles,
    OnPrepareResponse = SetCacheHeaders,
});

app.Run();
