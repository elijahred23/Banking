using Banking.Infrastructure;
using Banking.Web;
using Banking.Web.Realtime;
using Microsoft.AspNetCore.Authentication.Cookies;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddLocalSettings();

builder.Services.AddControllersWithViews();
builder.Services.AddSignalR();
builder.Services.AddSingleton<WireUpdateTracker>();
builder.Services.AddHostedService<WireUpdateBroadcaster>();
builder.Services.AddHostedService<OutboxPublisher>();
builder.Services.AddHostedService<Banking.Web.LabCoordinator>();
builder.Services.AddHostedService<BankReportWorker>();
builder.Services.AddHostedService<StatementWorker>();
builder.Services.AddScoped<LearningEvidenceService>();
builder.Services.AddScoped<StudioDayService>();
builder.Services.AddScoped<StudioCampaignService>();
builder.Services.AddScoped<StudioDayDashboardService>();
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.IdleTimeout = TimeSpan.FromHours(8);
});
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/auth/login";
        options.AccessDeniedPath = "/auth/access-denied";
        options.Cookie.Name = "FedwireLab.Auth.v2";
        options.Events.OnValidatePrincipal = context =>
        {
            if (context.Principal is { } user && BankSecurity.RefreshAllPermissions(user))
                context.ShouldRenew = true;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddBankingInfrastructure(builder.Configuration);

var app = builder.Build();
await app.Services.InitializeDatabaseAsync(seed: true);
if (args.Contains("--initialize-only", StringComparer.OrdinalIgnoreCase))
{
    return;
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

app.UseSession();
app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapHub<WireUpdatesHub>("/hubs/wires");
app.MapHub<FedFundsMarketHub>("/hubs/fed-funds");

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();


app.Run();
