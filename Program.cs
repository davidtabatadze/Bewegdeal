using Bewegdeal.Data;
using Bewegdeal.Data.Base;
using Bewegdeal.Data.Repositories;
using Bewegdeal.Data.Repositories.Abstractions;
using Bewegdeal.Jobs;
using Bewegdeal.Services;
using Bewegdeal.Tools;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace Bewegdeal
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            // ── Set Culture ─────────────────────────────────────────────────────────────
            var culture = new CultureInfo("de-DE"); // de-DE en-US
            var usCulture = new CultureInfo("en-US");
            culture.NumberFormat.NumberDecimalSeparator = usCulture.NumberFormat.NumberDecimalSeparator;
            culture.NumberFormat.NumberGroupSeparator = usCulture.NumberFormat.NumberGroupSeparator;
            culture.NumberFormat.CurrencyDecimalSeparator = usCulture.NumberFormat.NumberDecimalSeparator;
            culture.NumberFormat.CurrencyGroupSeparator = usCulture.NumberFormat.NumberGroupSeparator;
            //culture.DateTimeFormat.DateSeparator = usCulture.DateTimeFormat.DateSeparator;
            //culture.DateTimeFormat.ShortDatePattern = "dd/MM/yyyy";
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;

            // ── Thread pool ─────────────────────────────────────────────
            ThreadPool.GetMinThreads(out _, out var completionPortThreads);
            ThreadPool.SetMinThreads(100, completionPortThreads);

            var builder = WebApplication.CreateBuilder(args);

            // ── MVC ──────────────────────────────────────────────────────────────
            builder.Services.AddControllersWithViews();

            // ── SignalR ───────────────────────────────────────────────────────────
            builder.Services.AddSignalR();

            // ── Request limit ───────────────────────────────────────────
            builder.Services.AddRateLimiter(options => RequestLimitTool.Configure(options, builder.Configuration));

            // ── Authentication ────────────────────────────────────────────────────
            // Cookie auth is the primary scheme for in-scope controllers ([Authorize]).
            // AccessDeniedPath mirrors the old RequireAdminAttribute redirect target.
            builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(o =>
                {
                    o.LoginPath = "/Account/Login";
                    o.AccessDeniedPath = "/Home/Index";
                    o.ExpireTimeSpan = TimeSpan.FromHours(8);
                    o.SlidingExpiration = true;
                });

            // ── Data Protection ───────────────────────────────────────────────────
            var dataProtection = builder.Services.AddDataProtection().SetApplicationName("Bewegdeal");
            var keysPath = builder.Configuration["DataProtection:KeysPath"];
            if (!string.IsNullOrWhiteSpace(keysPath))
            {
                dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
            }

            // ── Cache ─────────────────────────────────────────────────────────────
            // Used by StatusRefreshMiddleware to throttle per-user DB status checks.
            builder.Services.AddMemoryCache();

            // ── Database ──────────────────────────────────────────────────────────
            // Provider and connection strings are read from Database section in appsettings.json.
            // Valid providers: "sqlite" (local dev) | "mysql" (production).
            var dbConfiguration = builder.Configuration.GetSection("Database");
            var dbProvider = dbConfiguration["Provider"] ?? "";

            if (!new List<string> { "sqlite", "mysql" }.Contains(dbProvider))
            {
                throw new InvalidOperationException(
                    $"Unsupported database provider '{dbProvider}'. Set Database:Provider to 'sqlite' or 'mysql' in appsettings.json."
                );
            }

            builder.Services.AddDbContext<SqlContext>(options =>
            {
                if (dbProvider == "sqlite")
                {
                    options.UseSqlite(dbConfiguration["Sqlite"] ?? "Data Source=bewegdeal.db");
                }
                if (dbProvider == "mysql")
                {
                    options.UseMySQL(dbConfiguration["MySql"] ?? "Server=localhost;Database=bewegdeal;User=root;Password=;");
                }
            });

            // ── Repositories ──────────────────────────────────────────────────────
            // Scoped per request — each request gets its own DbContext and repository instance.
            builder.Services.AddScoped<IUserRepository, UserRepository>();
            builder.Services.AddScoped<ISettingsRepository, SettingsRepository>();
            builder.Services.AddScoped<IRequestRepository, RequestRepository>();
            builder.Services.AddScoped<IRequestFileRepository, RequestFileRepository>();
            builder.Services.AddScoped<IRequestProposalRepository, RequestProposalRepository>();
            builder.Services.AddScoped<IFraudWordRepository, FraudWordRepository>();
            builder.Services.AddScoped<IInvoiceRepository, InvoiceRepository>();
            builder.Services.AddScoped<IChatRepository, ChatRepository>();

            // ── Storage ───────────────────────────────────────────────────────────
            // Files are stored on the local file system.
            // Base path is read from Storage:Local:Path in appsettings.json.
            builder.Services.AddSingleton<IFileStorageTool, FileStorageTool>();

            // ── Services ──────────────────────────────────────────────────────────
            // Scoped because FileService wraps IFileRepository (also scoped).
            builder.Services.AddScoped<BrevoService>();
            builder.Services.AddScoped<FileService>();
            builder.Services.AddScoped<SettingService>();
            builder.Services.AddScoped<UserService>();
            builder.Services.AddScoped<AccountService>();
            builder.Services.AddScoped<FraudWordService>();
            builder.Services.AddScoped<ProposalService>();
            builder.Services.AddScoped<ChatService>();
            builder.Services.AddScoped<ChatHubService>();
            builder.Services.AddScoped<RequestService>();
            builder.Services.AddScoped<RequestChatService>();
            builder.Services.AddScoped<InvoiceService>();
            builder.Services.AddScoped<DashboardService>();
            builder.Services.AddHostedService<InvoiceGenerationJob>();
            builder.Services.AddScoped<DataGeneratorTool>();

            // ── Email ─────────────────────────────────────────────────────────────
            // Reads Brevo:ApiKey, Brevo:FromEmail, Brevo:FromName from appsettings.json.
            BrevoTool.Configure(builder.Configuration);

            // ── Build ─────────────────────────────────────────────────────────────
            var app = builder.Build();

            // ── Startup: schema + seed ────────────────────────────────────────────
            // EnsureTablesAsync creates any missing tables using IF NOT EXISTS — safe on every run.
            // References must be seeded before Users (users reference role values).
            using (var scope = app.Services.CreateScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<SqlContext>();
                await context.EnsureTablesAsync();

                await ((IRepositorySeedable)scope.ServiceProvider.GetRequiredService<IUserRepository>()).Seed();
                await ((IRepositorySeedable)scope.ServiceProvider.GetRequiredService<ISettingsRepository>()).Seed();
                await ((IRepositorySeedable)scope.ServiceProvider.GetRequiredService<IFraudWordRepository>()).Seed();
                await scope.ServiceProvider.GetRequiredService<DataGeneratorTool>().Generate();
            }

            // ── Reverse proxy ─────────────────────────────────────────────────────
            app.UseForwardedHeaders(new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
            });

            // ── Middleware pipeline ───────────────────────────────────────────────
            if (!app.Environment.IsDevelopment())
            {
                app.UseExceptionHandler("/Home/Error");
                app.UseHsts();
            }

            // Empty-body error responses (404 etc.) render the shared error page; status code is kept
            app.UseStatusCodePagesWithReExecute("/Home/Error", "?code={0}");

            app.UseHttpsRedirection();
            app.UseRouting();
            app.UseRateLimiter();
            app.UseAuthentication();
            app.UseMiddleware<UserRefreshTool>();
            app.UseAuthorization();

            // ── Routes ────────────────────────────────────────────────────────────
            // Default route lands on the public landing page, not the admin dashboard.
            app.MapGet("/sw.js", async context =>
            {
                context.Response.Headers["Cache-Control"] = "no-cache";
                context.Response.ContentType = "application/javascript";
                await context.Response.SendFileAsync(
                    Path.Combine(app.Environment.WebRootPath, "sw.js"));
            }).DisableRateLimiting();

            app.MapStaticAssets().DisableRateLimiting();
            app.MapHub<ChatTool>("/hubs/chat").DisableRateLimiting();
            app.MapControllerRoute(
                name: "default",
                pattern: "{controller=Landing}/{action=Index}/{id?}")
                .WithStaticAssets();

            app.Run();
        }
    }
}
