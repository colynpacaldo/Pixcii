using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using MudBlazor.Services;
using Pixcii.Components;
using Pixcii.Data;
using Pixcii.Data.Models;
using Pixcii.Services;

var builder = WebApplication.CreateBuilder(args);

// Add Blazor Interactive Server services.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 10 * 1024 * 1024;
});
builder.Services.AddHttpClient();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
});
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});
if (!builder.Environment.IsDevelopment())
{
    builder.Logging.AddFilter("Microsoft.AspNetCore.DataProtection", LogLevel.Error);
    builder.Services.AddDataProtection()
        .SetApplicationName("Pixcii")
        .UseEphemeralDataProtectionProvider();
}

// Configure cookie-based authentication for Pixcii accounts.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/studio";
        options.Cookie.Name = "Pixcii.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromDays(14);
        options.SlidingExpiration = true;
    });
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();

// Register MudBlazor UI services.
builder.Services.AddMudServices();

// Configure EF Core (supports Sqlite or Postgres/Supabase via appsettings.json).
var dbProvider = builder.Configuration["Database:Provider"] ?? "Sqlite";
builder.Services.AddDbContextFactory<AppDbContext>(options =>
{
    if (dbProvider.Equals("Postgres", StringComparison.OrdinalIgnoreCase) ||
        dbProvider.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase) ||
        dbProvider.Equals("Supabase", StringComparison.OrdinalIgnoreCase))
    {
        var pgConn = builder.Configuration.GetConnectionString("PostgresConnection")
            ?? builder.Configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("PostgreSQL connection string is missing.");
        options.UseNpgsql(pgConn);
    }
    else
    {
        var sqliteConn = builder.Configuration.GetConnectionString("DefaultConnection")
            ?? "Data Source=pixcii.db";
        options.UseSqlite(sqliteConn);
    }
});

// Register Pixcii studio state, auth, conversion, undo, autosave, media, export & data services.
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<UserSessionService>();
builder.Services.AddScoped<UndoService>();
builder.Services.AddScoped<StudioStateService>();
builder.Services.AddScoped<ProjectService>();
builder.Services.AddScoped<StudioConversionService>();
builder.Services.AddScoped<AutosaveService>();
builder.Services.AddSingleton<MediaConversionService>();
builder.Services.AddSingleton<ExportService>();

var app = builder.Build();

// Ensure database schema and seed palettes exist at startup.
await using (var scope = app.Services.CreateAsyncScope())
{
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
    await using var db = await dbFactory.CreateDbContextAsync();
    if (db.Database.IsNpgsql())
    {
        var tableCount = await db.Database
            .SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'CustomPalettes'")
            .OrderBy(v => v)
            .FirstAsync();
        if (tableCount == 0)
        {
            var creator = db.GetService<IRelationalDatabaseCreator>();
            await creator.CreateTablesAsync();
        }
        else
        {
            await db.Database.ExecuteSqlRawAsync(
                """ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "AvatarDataUrl" text NULL;""");
        }

        if (!await db.CustomPalettes.AnyAsync())
        {
            db.CustomPalettes.AddRange(
                new CustomPalette
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111101"),
                    Name = "GameBoy 4-Color",
                    HexColorsJson = """["#0F380F","#306230","#8BAC0F","#9BBC0F"]""",
                    CreatedBy = "Pixcii Built-in"
                },
                new CustomPalette
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111102"),
                    Name = "PICO-8",
                    HexColorsJson = """["#000000","#1D2B53","#7E2553","#008751","#AB5236","#5F574F","#C2C3C7","#FFF1E8","#FF004D","#FFA300","#FFEC27","#00E436","#29ADFF","#83769C","#FF77A8","#FFCCAA"]""",
                    CreatedBy = "Pixcii Built-in"
                },
                new CustomPalette
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111103"),
                    Name = "NES Retro",
                    HexColorsJson = """["#000000","#FCFCFC","#BCBCBC","#7C7C7C","#A40000","#F83800","#AC7C00","#F8B800","#005800","#00A800","#0078F8","#3CBCFC","#0000BC","#6844FC","#D800CC","#F878F8"]""",
                    CreatedBy = "Pixcii Built-in"
                },
                new CustomPalette
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111104"),
                    Name = "Matrix Terminal",
                    HexColorsJson = """["#020B04","#06290F","#0D5E22","#16A34A","#22C55E","#4ADE80","#86EFAC","#DCFCE7"]""",
                    CreatedBy = "Pixcii Built-in"
                });
            await db.SaveChangesAsync();
        }
    }
    else
    {
        await db.Database.MigrateAsync();
    }
}

// Configure the HTTP request pipeline.
app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
else
{
    app.UseHttpsRedirection();
}

app.UseResponseCompression();
app.UseStaticFiles();
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

app.UseAntiforgery();
app.UseAuthentication();
app.UseAuthorization();

app.MapPost("/auth/register", async (
    RegisterRequest request,
    AccountService accountService,
    HttpContext httpContext,
    CancellationToken ct) =>
{
    var (success, error, user) = await accountService.RegisterAsync(
        request.Username,
        request.DisplayName,
        request.Email,
        request.Password,
        ct);

    if (!success || user is null)
    {
        return Results.BadRequest(new { error = error ?? "Registration failed." });
    }

    var principal = AccountService.BuildClaimsPrincipal(user);
    await httpContext.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        principal,
        new AuthenticationProperties { IsPersistent = true });

    return Results.Ok(new { user.Id, user.Username, user.DisplayName });
});

app.MapPost("/auth/login", async (
    LoginRequest request,
    AccountService accountService,
    HttpContext httpContext,
    CancellationToken ct) =>
{
    var (success, error, user) = await accountService.AuthenticateAsync(
        request.Username,
        request.Password,
        ct);

    if (!success || user is null)
    {
        return Results.Json(new { error = error ?? "Invalid username or password." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var principal = AccountService.BuildClaimsPrincipal(user);
    await httpContext.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        principal,
        new AuthenticationProperties { IsPersistent = true });

    return Results.Ok(new { user.Id, user.Username, user.DisplayName });
});

app.MapPost("/auth/logout", async (HttpContext httpContext) =>
{
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Ok();
});

app.MapPost("/auth/update-credentials", async (
    UpdateCredentialsRequest request,
    HttpContext httpContext,
    AccountService accountService,
    CancellationToken ct) =>
{
    var currentUser = UserSessionService.FromPrincipal(httpContext.User);
    if (currentUser is null)
    {
        return Results.Unauthorized();
    }

    var (success, error, updatedUser) = await accountService.UpdateAccountCredentialsAsync(
        currentUser.Id,
        request.CurrentPassword,
        request.Username,
        request.Email,
        request.NewPassword,
        ct);

    if (!success || updatedUser is null)
    {
        return Results.BadRequest(new { error = error ?? "Failed to update account settings." });
    }

    var principal = AccountService.BuildClaimsPrincipal(updatedUser);
    await httpContext.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        principal,
        new AuthenticationProperties { IsPersistent = true });

    return Results.Ok(new { updatedUser.Id, updatedUser.Username, updatedUser.DisplayName });
});

app.MapPost("/auth/delete-account", async (
    HttpContext httpContext,
    AccountService accountService,
    CancellationToken ct) =>
{
    var currentUser = UserSessionService.FromPrincipal(httpContext.User);
    if (currentUser is null)
    {
        return Results.Unauthorized();
    }

    var (success, error) = await accountService.DeleteAccountAsync(currentUser.Id, ct);
    if (!success)
    {
        return Results.BadRequest(new { error = error ?? "Failed to delete account." });
    }

    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Ok();
});

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

internal sealed record RegisterRequest(string Username, string DisplayName, string Email, string Password);
internal sealed record LoginRequest(string Username, string Password);
internal sealed record UpdateCredentialsRequest(string CurrentPassword, string Username, string Email, string? NewPassword);
