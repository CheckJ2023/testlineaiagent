using isRock.Template;

var builder = WebApplication.CreateBuilder(args);

// Configure the port for Cloud Run
var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

// Add services to the container.

builder.Services.AddControllers();
builder.Services.AddMemoryCache();
// Enable background worker only when explicitly configured.
var enableNewsBackgroundService = builder.Configuration.GetValue<bool>("EnableNewsBackgroundService");
if (enableNewsBackgroundService)
{
    builder.Services.AddHostedService<HourlyNewsAgentService>();
}
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}
else
{
    app.UseHttpsRedirection();
}

app.UseAuthorization();

app.MapControllers();

app.Run();
