# Titanium Analytics – Extreme & Change Analytics Lab (.NET 8)

The C# / .NET 8 version of the Python app in `..\working\extreme_analytics_lab`:
the same analysis engine, the same `/api` routes and JSON, the same `config.ini` /
`config.local.ini` settings and the same SQL Server history database, plus a new **Angular**
front end. The original page is kept at **/classic**.

## Solution layout

| Project | What it is |
|---|---|
| `src/TitaniumAnalytics.Core` | Analysis engine (Extreme, Change, Persistence, Materiality; 6 baseline methods), CSV/XLSX reader and layout normalisation, report facts, settings. No NuGet packages. |
| `src/TitaniumAnalytics.AI` | AI wording for reports and **Ask AI** (OpenAI or Azure OpenAI over `HttpClient`), with the number check that removes any sentence whose numbers are not in the facts. |
| `src/TitaniumAnalytics.Reports` | Word and Excel reports written as Office Open XML (no NuGet packages) with native, editable charts: trends, statistical, AI results, due diligence, evaluation, questions. |
| `src/TitaniumAnalytics.Data` | Report history database (SQL Server, `Microsoft.Data.SqlClient`): writer and History tab reader, same `ta` / `stg` schema. |
| `src/TitaniumAnalytics.Web` | ASP.NET Core minimal API + pages, login for server mode, email, large-result cache. |
| `src/titanium-analytics-ui` | Angular 22 app (standalone components, signals). Builds into `TitaniumAnalytics.Web\wwwroot\ui`. |
| `tests/TitaniumAnalytics.Tests` | xUnit tests, including **every cell of the Python results** for all 6 methods. |
| `tools/ParityCheck` | Compares the C# loader, engine and facts with the Python app's output (`tools/make_reference.py`). |
| `tools/api_parity.py` | Sends the same requests to the Python and .NET apps and compares the JSON. |
| `database/` | The SQL Server scripts, copied unchanged from the Python app. |

## Requirements

* .NET 8 SDK (8.0.100 or later): `winget install Microsoft.DotNet.SDK.8`
* Node.js 22.12 or later for the Angular app: `winget install OpenJS.NodeJS.LTS`
* SQL Server (Express is fine) only if you use the report history.

## Run it

```powershell
.\start.ps1                     # builds the Angular app the first time, then opens http://127.0.0.1:5100
```

or step by step:

```powershell
cd src\titanium-analytics-ui; npm ci; npm run build; cd ..\..
dotnet run --project src\TitaniumAnalytics.Web
```

* `/` the Angular app (Analysis, History, About)
* `/classic` the original page (every screen of the Python app; buttons for features that are not ported yet show "not in the .NET version yet")

**Settings:** the app reads `config.ini` and then `config.local.ini` from the solution folder (or from `APP_ROOT`).
You can copy your existing `config.local.ini` from the Python app unchanged. The same environment variables
still work (`OPENAI_API_KEY`, `APP_MODE`, `APP_PASSWORD`, `TAL_HISTORY_SERVER` …). Notes:

* SQL Server: .NET connects with SqlClient, so `[history] dsn` and `driver` are not used. Set `server` (as in SSMS, e.g. `.\SQLEXPRESS`), or give a full `connection_string`.
* Azure OpenAI (optional): `[openai] provider = azure`, `endpoint`, `deployment`, `api_version`.
* Email: port 587 with STARTTLS (System.Net.Mail does not support implicit SSL on 465).

## Visual Studio 2022 (17.10 or later)

Open `TitaniumAnalytics.sln`. It contains the .NET projects and the Angular project
(`titanium-analytics-ui.esproj`). To debug both: **Solution > Configure Startup Projects > Multiple startup projects**,
start `TitaniumAnalytics.Web` and `titanium-analytics-ui`. The Angular dev server (http://localhost:4200)
sends `/api` to the API on 127.0.0.1:5100. Launch profiles: *local* (no login) and *server mode (login)*.
Tests appear in Test Explorer (xUnit for C#, Vitest for Angular).

## VS Code

Open the solution folder and install the recommended extensions (C# Dev Kit, Angular Language Service, SQL Server).
* **Run and Debug > "Full stack: API + Angular"** starts the API and `ng serve`, then opens Chrome.
* **Terminal > Run Task**: `build: .NET`, `test: .NET`, `angular: build`, `angular: test`, `parity: engine vs Python`, `publish: Windows server (folder)`.

## Tests and parity with the Python app

```powershell
dotnet test tests\TitaniumAnalytics.Tests             # 25 tests incl. every cell vs Python, all 6 methods
cd src\titanium-analytics-ui; npm run test:ci
# full comparison with your Python app's own output:
cd ..\working\extreme_analytics_lab
.venv\Scripts\python.exe "..\..\C#.Net8\tools\make_reference.py" "..\..\C#.Net8\tools\reference"
cd "..\..\C#.Net8"
dotnet run --project tools\ParityCheck -- tools\reference ..\working\extreme_analytics_lab
```

What was checked when this port was made (see PORTING_STATUS.md): 290/290 engine, loader and facts checks
against the Python app (CSV, Excel, two-site "All sites" files, all 6 methods), and the `/api/upload`,
`/api/time_range` and `/api/analyze` answers compared field by field with the running Flask app.

## Publish (Windows server / IIS)

```powershell
.\build.ps1          # build, test, then publish to .\publish (Angular included)
```

Copy `publish` to the server, add `config.local.ini` next to `config.ini` (with `[app] mode = server`,
`[server] password` and `secret_key`), and host it with IIS (ASP.NET Core Hosting Bundle 8) or run
`TitaniumAnalytics.Web.exe --urls http://0.0.0.0:5100` as a service. Server mode will not start without a
password and a secret key of at least 16 characters.
