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

builder.Services.AddDbContext<OpsDb>(o => o.UseSqlite($"Data Source={database}"));
builder.Services.AddSingleton<TimeProvider, DemoClock>();
builder.Services.AddScoped<RiskReportService>();
builder.Services.AddScoped<TransferService>();
builder.Services.AddScoped<QualityIncidentService>();
builder.Services.AddSingleton<DamageDraftStore>();
builder.Services.AddSingleton<FiledPhotos>();
builder.Services.AddSingleton(sp => new PhotoStore(sp.GetRequiredService<IWebHostEnvironment>()));   // photographs live outside the web root, under a photos folder in the application directory
builder.Services.AddSingleton<PendingPhotoStore>();   // uploads waiting to be filed: real files on disk until submit
builder.Services.AddSingleton<PhotoUploadService>();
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
    await db.Database.MigrateAsync();
    await SeedData.AddAsync(db);
}
// Photographs are deleted with the database each start, so no stray images accumulate (Q2)
var photoStore = app.Services.GetRequiredService<PhotoStore>();
photoStore.EnsureFolder();
photoStore.Clear();
app.Services.GetRequiredService<FiledPhotos>().Clear();   // and nothing remembers incidents that no longer exist

app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();

public partial class Program;
