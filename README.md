# Pixcii

**Pixcii** is a web-based **Pixel Art & Text Art (ASCII) Studio** built with **.NET 10 Blazor Interactive Server**, **MudBlazor**, **Tailwind CSS v4**, **SixLabors.ImageSharp**, and **Entity Framework Core** (supporting both **SQLite** for local development and **PostgreSQL / Supabase** in production).

---

## Features

### Studio (`/`, `/studio`, `/studio/{ProjectId}`)
- **Flexible Image Input:** Upload PNG, JPG, or WebP files (up to 5 MB), paste from clipboard, drag-and-drop, load from an image URL, start from a blank canvas, or try 6 built-in sample artworks (*Synthwave*, *Mountain sunset*, *Flower*, *Cat*, *Ocean*, *Apple*).
- **Dual Art Modes:**
  - **Pixel Art:** Preserves original image colors by default (`Original colors`), or quantizes to built-in palettes (*GameBoy 4-Color*, *PICO-8*, *NES Retro*, *Matrix Terminal*) and user-created custom palettes with optional Floyd–Steinberg dithering.
  - **Text Art (ASCII):** Converts images into character grids using built-in ramps (*Classic*, *Dense*, *Blocks*, *Minimal*, or *Custom*), quick presets (*Classic*, *Newsprint*, *Green glow*, *Color blocks*), Sobel edge emphasis, dark/light backgrounds, and `Full color`, `White`, `Black`, or `Custom` color-wheel text colors.
- **Fine-Tuning Inspector:** Adjust `Detail` (ASCII columns or pixel grid size), `Text shape` (font aspect ratio), `Brightness`, `Contrast`, and `Invert light and dark`. Controls are disabled until an image or canvas is active.
- **Interactive Canvas & Touch Up:**
  - `Show original` (side-by-side or interactive comparison slider), `Grid` toggle, and `40%–250%` zoom.
  - Directional `Top` / `Bottom` / `Left` / `Right` 1-row/column canvas resizing (`-` / `+`) without stretching existing artwork.
  - **Touch up** mode with `Brush` (`B`), `Eraser` (`E`), `Text brush` (in Text art mode), `Fill` (`G`), `Picker` (`I`), active color picker, quick character stamps, `Clear picture`, and multi-step `Undo` / `Redo` (`Ctrl/Cmd+Z`, `Ctrl/Cmd+Y`).
- **Export & Autosave:** Download artwork as PNG, JPG, WebP, or text, with local draft autosave.

### Community Gallery (`/gallery`)
- Browse public Pixel art and Text art creations, filter by **All**, **Text art**, **Pixel art**, or **My projects** (`/gallery?filter=Mine`).
- Search by artwork title, artist, or remix attribution; sort/filter by `Newest`, `Oldest`, and (in **My projects**) `Public` or `Private`.
- **Open** artworks in the studio, **Edit a copy** (remix with attribution), or click any poster's name to view their public artist profile.

### Accounts & Profiles (`/profile`, `/profile/{Username}`)
- Cookie-authenticated accounts (`/auth/register`, `/auth/login`, `/auth/logout`, `/auth/update-credentials`, `/auth/delete-account`) with username, display name, valid email validation, and 8+ character password requirements (letter + number).
- **Private Profile (`/profile`):** View account details (including private email), edit display name and public bio, update username/email/password in **Account settings**, manage saved public artworks, or permanently delete your account with confirmation.
- **Public Artist Profile (`/profile/{Username}`):** View an artist's public display name, `@username`, bio, join date, and published public artworks without exposing private information.

---

## Tech Stack

- **Framework:** ASP.NET Core / Blazor Interactive Server (`.NET 10.0`)
- **UI & Styling:** `MudBlazor` (`9.14.0`), `Tailwind CSS` (`@tailwindcss/cli` `^4.3.5`)
- **Image Processing:** `SixLabors.ImageSharp` (`3.1.12`) + custom HTML5 Canvas editor (`wwwroot/js/canvasEditor.js`)
- **Database & ORM:** Entity Framework Core `10.0.0` (`Microsoft.EntityFrameworkCore.Sqlite` & `Npgsql.EntityFrameworkCore.PostgreSQL`)

---

## Project Structure

```text
Pixcii/
├── Components/
│   ├── Layout/MainLayout.razor      # Top navigation bar, user menu, footer
│   ├── Pages/
│   │   ├── Studio.razor             # Main studio workspace (/, /studio)
│   │   ├── Gallery.razor            # Public & personal artwork gallery (/gallery)
│   │   └── Profile.razor            # Private & public artist profiles (/profile)
│   └── Studio/                      # Inspector, Stage, AuthDialog, DownloadPopover, etc.
├── Data/
│   ├── AppDbContext.cs              # EF Core context & built-in palette seed data
│   ├── Migrations/                  # SQLite EF Core migrations
│   └── Models/                      # UserAccount, StudioProject, CustomPalette
├── Services/                        # AccountService, ProjectService, MediaConversionService, etc.
├── Styles/app.css                   # Tailwind CSS source
├── wwwroot/                         # Compiled CSS, JS canvas/export helpers, SVG favicon
├── Dockerfile                       # Multi-stage .NET 10 + Node 22 build for Render
├── appsettings.json                 # Default SQLite & Postgres configuration
└── Program.cs                       # App startup, DB initialization, auth & endpoints
```

---

## Local Development

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js](https://nodejs.org/) (used automatically by `Pixcii.csproj` to run `npm run css:build` during build)

### Run with SQLite (Default)
```powershell
git clone https://github.com/colynpacaldo/Pixcii.git
cd Pixcii
dotnet run
```
The app will initialize `pixcii.db`, apply EF Core migrations, seed built-in palettes, and listen on `http://localhost:5094`.

### Run with Supabase (PostgreSQL)
Configure your Supabase **Session Pooler** connection string using User Secrets (keeps credentials out of Git):
```powershell
dotnet user-secrets init
dotnet user-secrets set "Database:Provider" "Supabase"
dotnet user-secrets set "ConnectionStrings:PostgresConnection" "Host=YOUR_SUPABASE_POOLER_HOST;Port=5432;Database=postgres;Username=postgres.YOUR_PROJECT_REF;Password=YOUR_DB_PASSWORD;SSL Mode=Require;Trust Server Certificate=true"
dotnet run
```

---

## Deploying to Render (with Supabase)

1. Push this repository to GitHub.
2. In **Render**, create a **New Web Service** connected to your GitHub repo and select **Docker** as the runtime (uses [Dockerfile](Dockerfile)).
3. Add the following **Environment Variables** in Render:
   - `Database__Provider` = `Supabase`
   - `ConnectionStrings__PostgresConnection` = your Supabase Session Pooler connection string
4. Deploy. On startup, `Program.cs` creates the PostgreSQL tables (`Users`, `StudioProjects`, `CustomPalettes`) if missing, seeds the built-in palettes, and serves the app on Render's `PORT`.
