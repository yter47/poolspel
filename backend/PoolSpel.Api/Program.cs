using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Services;

// ---------------------------------------------------------------------------
// Svenska Spels API-konfiguration
// ---------------------------------------------------------------------------
// Korrekt bas-URL för Svenska Spels öppna API (sporten fotboll = produktid 1)
const string SvenskaSpelBaseUrl = "https://api.spela.svenskaspel.se/draw/1/";
const string UserAgent = "PoolSpelApp/1.0 (educational project)";
const string AllowedOrigin = "http://localhost:4200";

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------------------
// Tjänster
// ---------------------------------------------------------------------------

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "PoolSpel API", Version = "v1" });
});

// In-memory cache för att cacha Svenska Spels API-svar (5 minuter)
builder.Services.AddMemoryCache();

// Typed HttpClient mot Svenska Spels öppna API
builder.Services.AddHttpClient<SvenskaSpelClient>(client =>
{
    client.BaseAddress = new Uri(SvenskaSpelBaseUrl);
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
});

// API-Football typed HttpClient
builder.Services.AddHttpClient<ApiFootballClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["ApiFootball:BaseUrl"] ?? "https://v3.football.api-sports.io/");
    client.Timeout = TimeSpan.FromSeconds(15);
    client.DefaultRequestHeaders.Add("x-rapidapi-key", builder.Configuration["ApiFootball:ApiKey"] ?? "");
    client.DefaultRequestHeaders.Add("x-rapidapi-host", "v3.football.api-sports.io");
});

// Anthropic Claude API typed HttpClient (30 sekunder timeout för AI-analys)
builder.Services.AddHttpClient<AnthropicClient>(client =>
{
    client.BaseAddress = new Uri("https://api.anthropic.com/");
    client.Timeout = TimeSpan.FromSeconds(60);
    client.DefaultRequestHeaders.Add("x-api-key", builder.Configuration["Anthropic:ApiKey"] ?? "");
    client.DefaultRequestHeaders.Add("anthropic-version", "2023-06-01");
});

// Applikationstjänster
builder.Services.AddScoped<IDrawService, DrawService>();
builder.Services.AddScoped<ISystemService, SystemService>();

// Nya tjänster – iteration 2
builder.Services.AddScoped<IFootballStatsService, FootballStatsService>();
builder.Services.AddScoped<IAnalysisService, AnalysisService>();

// ---------------------------------------------------------------------------
// Framtida PostgreSQL-integration:
// Avkommentera nedanstående och skapa DrawRepository när databasen läggs till.
//
//   builder.Services.AddScoped<IDrawRepository, DrawRepository>();
//   builder.Services.AddNpgsqlDataSource(builder.Configuration.GetConnectionString("DefaultConnection")!);
// ---------------------------------------------------------------------------

// CORS – tillåt Angular-dev-servern på port 4200
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(AllowedOrigin)
              .AllowAnyHeader()
              .AllowAnyMethod();
    });
});

// ---------------------------------------------------------------------------
// Pipeline
// ---------------------------------------------------------------------------

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// OBS: UseHttpsRedirection är borttaget för att förenkla lokal utveckling.
// Lägg till det igen för produktion.

app.UseCors();
app.UseAuthorization();
app.MapControllers();

app.Run();
