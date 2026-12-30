using Larkfield.Web.Assistant;
using Larkfield.Web.Data;
using Larkfield.Web.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// The demo's sign-in has no passwords and its data is wiped on every start
if (!builder.Environment.IsDevelopment())
    throw new InvalidOperationException("This demo only runs in Development. It needs real sign-in before it can be deployed.");

var database = builder.Configuration["Database"] ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "larkfield.db");
Directory.CreateDirectory(Path.GetDirectoryName(database)!);
// Named after the database and emptied with it, so two databases in one folder don't share photographs
var photos = new PhotoStore(Path.GetFullPath(Path.ChangeExtension(database, null) + "-photos"));

builder.Services.AddDbContext<OpsDb>(o => o.UseSqlite($"Data Source={database}"));
builder.Services.AddSingleton<TimeProvider, DemoClock>();
builder.Services.AddScoped<RiskReportService>();
builder.Services.AddScoped<TransferService>();
builder.Services.AddSingleton(photos);
builder.Services.AddSingleton<DamageReportStore>();
builder.Services.AddScoped<DamageDescriber>();
builder.Services.AddScoped<QualityIncidentService>();
builder.Services.AddScoped<StockCheckHandler>();
builder.Services.AddScoped<IMessageSender, LocalMessageSender>();
builder.Services.AddAssistant(builder.Configuration);
builder.Services.AddSingleton<OutboxDispatcher>();
builder.Services.AddHostedService(s => s.GetRequiredService<OutboxDispatcher>());
builder.Services.AddControllersWithViews(o => o.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o => { o.LoginPath = "/sign-in"; o.AccessDeniedPath = "/denied"; });
builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<OpsDb>();
    await db.Database.EnsureDeletedAsync();
    photos.DeleteAll();
    await db.Database.MigrateAsync();
    await SeedData.AddAsync(db);
}

app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();

public partial class Program;
