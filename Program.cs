using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using MudBlazor.Services;
using Pixcii.Components;
using Pixcii.Data;
using Pixcii.Services;

var builder = WebApplication.CreateBuilder(args);

// Add Blazor Interactive Server services.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddHttpClient();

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
    await db.Database.MigrateAsync();
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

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
