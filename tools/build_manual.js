const fs = require("fs");
const {
  Document, Packer, Paragraph, TextRun, HeadingLevel, AlignmentType, LevelFormat, Table, TableRow, TableCell,
  WidthType, ShadingType, BorderStyle, TableOfContents, Footer, Header, PageNumber, PageBreak, TabStopType,
} = require("docx");

const FONT = "Arial", MONO = "Consolas";
const INK = "1F2A33", BLUE = "2F6FED", MUTED = "5D6975", LINE = "D5DBE1";
const PAGE_W = 12240, MARGIN = 1440, CONTENT = PAGE_W - 2 * MARGIN; // 9360

// ------------------------------------------------------------------ helpers
let stepInstance = 0;
const spacers = new Set();
const children = [];
const add = (...p) => children.push(...p);

function runs(text, opts = {}) {
  // **bold** and `code` inside text
  const out = [];
  const re = /(\*\*[^*]+\*\*|`[^`]+`)/g;
  let last = 0, m;
  while ((m = re.exec(text))) {
    if (m.index > last) out.push(new TextRun({ text: text.slice(last, m.index), ...opts }));
    const t = m[0];
    if (t.startsWith("**")) out.push(new TextRun({ text: t.slice(2, -2), bold: true, ...opts }));
    else out.push(new TextRun({ text: t.slice(1, -1), font: MONO, size: 19, color: "24313C", ...opts }));
    last = m.index + t.length;
  }
  if (last < text.length) out.push(new TextRun({ text: text.slice(last), ...opts }));
  return out;
}

const H1 = t => (spacers.has(children[children.length - 1]) && children.pop(), add(new Paragraph({ heading: HeadingLevel.HEADING_1, pageBreakBefore: true, children: [new TextRun(t)] })));
const H1nb = t => add(new Paragraph({ heading: HeadingLevel.HEADING_1, children: [new TextRun(t)] }));
const H2 = t => add(new Paragraph({ heading: HeadingLevel.HEADING_2, children: [new TextRun(t)] }));
const H3 = t => add(new Paragraph({ heading: HeadingLevel.HEADING_3, children: [new TextRun(t)] }));
const P = t => add(new Paragraph({ spacing: { after: 120 }, children: runs(t) }));
const Bul = (...items) => items.forEach(t => add(new Paragraph({ numbering: { reference: "bullets", level: 0 }, spacing: { after: 60 }, children: runs(t) })));

/** A numbered procedure; numbering restarts at 1 for every call. items: string or [string, ...code lines] */
function Steps(...items) {
  stepInstance++;
  for (const it of items) {
    const [text, ...extra] = Array.isArray(it) ? it : [it];
    add(new Paragraph({ numbering: { reference: "steps", level: 0, instance: stepInstance }, spacing: { before: 60, after: 60 }, children: runs(text) }));
    for (const e of extra) {
      if (typeof e === "string") Code([e], 360);
      else if (e.code) Code(e.code, 360);
      else if (e.note) Note(e.note, 360);
      else if (e.bullets) e.bullets.forEach(b => add(new Paragraph({ numbering: { reference: "bullets", level: 1 }, spacing: { after: 40 }, children: runs(b) })));
    }
  }
}

function Code(lines, indent = 0) {
  lines.forEach((l, i) => add(new Paragraph({
    indent: { left: indent + 120, right: 120 },
    shading: { type: ShadingType.CLEAR, fill: "F3F5F7", color: "auto" },
    border: {
      left: { style: BorderStyle.SINGLE, size: 12, color: BLUE, space: 6 },
      ...(i === 0 ? { top: { style: BorderStyle.SINGLE, size: 2, color: "F3F5F7", space: 4 } } : {}),
      ...(i === lines.length - 1 ? { bottom: { style: BorderStyle.SINGLE, size: 2, color: "F3F5F7", space: 4 } } : {}),
    },
    spacing: { before: i === 0 ? 80 : 0, after: i === lines.length - 1 ? 140 : 0, line: 260 },
    keepLines: true, keepNext: i < lines.length - 1,
    children: [new TextRun({ text: l || " ", font: MONO, size: 18, color: l.trim().startsWith("#") ? "5D6975" : "1F2A33" })],
  })));
}

function Note(text, indent = 0, kind = "note") {
  const color = kind === "warn" ? "B3261E" : BLUE;
  const fill = kind === "warn" ? "FDECEA" : "EAF1FF";
  const label = kind === "warn" ? "Important: " : "Note: ";
  add(new Paragraph({
    indent: { left: indent + 120, right: 120 },
    shading: { type: ShadingType.CLEAR, fill, color: "auto" },
    border: { left: { style: BorderStyle.SINGLE, size: 18, color, space: 8 } },
    spacing: { before: 100, after: 160, line: 276 },
    children: [new TextRun({ text: label, bold: true, color }), ...runs(text)],
  }));
}
const Warn = (t, indent = 0) => Note(t, indent, "warn");

function Tbl(headers, rows, widths) {
  const total = widths.reduce((a, b) => a + b, 0);
  const border = { style: BorderStyle.SINGLE, size: 4, color: LINE };
  const borders = { top: border, bottom: border, left: border, right: border };
  const cell = (t, w, head) => new TableCell({
    width: { size: w, type: WidthType.DXA }, borders,
    shading: head ? { type: ShadingType.CLEAR, fill: "1F2A33", color: "auto" } : undefined,
    margins: { top: 70, bottom: 70, left: 110, right: 110 },
    children: [new Paragraph({ children: runs(t, head ? { bold: true, color: "FFFFFF" } : {}) })],
  });
  add(new Table({
    width: { size: total, type: WidthType.DXA }, columnWidths: widths,
    rows: [
      new TableRow({ tableHeader: true, children: headers.map((h, i) => cell(h, widths[i], true)) }),
      ...rows.map(r => new TableRow({ cantSplit: true, children: r.map((c, i) => cell(c, widths[i], false)) })),
    ],
  }));
  const spacer = new Paragraph({ spacing: { after: 120 }, children: [] });
  spacers.add(spacer);
  add(spacer);
}

// ------------------------------------------------------------------ title page
add(new Paragraph({ spacing: { before: 2600, after: 360, line: 240 }, children: [new TextRun({ text: "TITANIUM ANALYTICS", bold: true, color: BLUE, size: 26 })] }));
add(new Paragraph({ spacing: { before: 0, after: 200, line: 240 }, children: [new TextRun({ text: "Extreme & Change Analytics Lab", bold: true, size: 56, color: INK })] }));
add(new Paragraph({ spacing: { after: 480 }, border: { bottom: { style: BorderStyle.SINGLE, size: 18, color: BLUE, space: 12 } },
  children: [new TextRun({ text: ".NET 8 + Angular edition", size: 36, color: MUTED })] }));
add(new Paragraph({ spacing: { after: 160 }, children: [new TextRun({ text: "Installation and developer setup manual", bold: true, size: 32, color: INK })] }));
add(new Paragraph({ spacing: { after: 100 }, children: [new TextRun({ text: "From a new Windows PC to a running app: tools, database, settings, building, running, Visual Studio, VS Code, publishing, keeping everything up to date, and troubleshooting.", size: 22, color: MUTED })] }));
add(new Paragraph({ spacing: { before: 1800, after: 60 }, children: [new TextRun({ text: "App version: 2.0.0-net8", size: 20, color: MUTED })] }));
add(new Paragraph({ spacing: { after: 60 }, children: [new TextRun({ text: "Manual date: December 10, 2026", size: 20, color: MUTED })] }));
add(new Paragraph({ children: [new TextRun({ text: "Solution folder: …\\Titanium Intelligent Solution\\Titanium Analytics\\C#.Net8", size: 20, color: MUTED })] }));

// ------------------------------------------------------------------ contents
add(new Paragraph({ pageBreakBefore: true, spacing: { after: 200 }, children: [new TextRun({ text: "Contents", bold: true, size: 32, color: INK })] }));
add(new TableOfContents("Contents", { hyperlink: true, headingStyleRange: "1-2" }));
add(new Paragraph({ spacing: { before: 200 }, children: [new TextRun({ text: "If the contents list is empty or out of date, right-click it in Word and choose Update Field > Update entire table.", italics: true, size: 18, color: MUTED })] }));

// ================================================================== 1
H1("1. Overview");
P("Titanium Analytics – Extreme & Change Analytics Lab finds extreme values, abnormal changes and persistent shifts in building sensor data (for example AHU temperatures). This edition is the C# / .NET 8 port of the Python app in `working\\extreme_analytics_lab`. It gives the same results (checked cell by cell against the Python app), uses the same settings files and the same SQL Server history database, and adds a new Angular front end.");
H2("1.1 What gets installed");
Tbl(["Part", "What it is", "Folder"], [
  ["Core", "Analysis engine (6 baseline methods, persistence, change, materiality), CSV / Excel reader, report facts", "src\\TitaniumAnalytics.Core"],
  ["AI", "Ask AI and report wording through OpenAI or Azure OpenAI, with a check that removes any number not in the facts", "src\\TitaniumAnalytics.AI"],
  ["Data", "Report history in SQL Server (database PBI_Projects)", "src\\TitaniumAnalytics.Data"],
  ["Web", "ASP.NET Core API and pages, login, email", "src\\TitaniumAnalytics.Web"],
  ["Angular app", "The new screens: Analysis, History, About", "src\\titanium-analytics-ui"],
  ["Classic page", "The original Python app page, unchanged, served at /classic", "src\\TitaniumAnalytics.Web\\wwwroot\\static"],
  ["Tests", "25 xUnit tests incl. a cell-by-cell comparison with the Python engine", "tests\\TitaniumAnalytics.Tests"],
  ["Database scripts", "Create / upgrade / check the history database", "database"],
], [1700, 4660, 3000]);
H2("1.2 Addresses and ports");
Tbl(["Address", "What you see", "Needs"], [
  ["http://127.0.0.1:5100", "The app (Angular screens). Use this normally.", "The .NET app running"],
  ["http://127.0.0.1:5100/classic", "The original page (all screens of the Python app)", "The .NET app running"],
  ["http://localhost:4200", "The Angular screens with live reload while you edit them", "The .NET app AND the Angular dev server"],
], [3000, 4160, 2200]);
H2("1.3 The order of this manual");
P("Do the chapters in order the first time. Chapters 3 to 8 get the app running. Chapters 9 and 10 are for working on the code in Visual Studio or VS Code. Chapter 11 publishes the app to a server, chapter 12 keeps everything up to date, and chapter 13 lists the problems you may meet and their fixes.");
Tbl(["You want to…", "Do chapters"], [
  ["Only use the app on this PC", "2, 3 (.NET + Node.js), 4, 5, 6, 7, 8"],
  ["Change the code in Visual Studio", "Above + 3 (Visual Studio) + 9"],
  ["Change the code in VS Code", "Above + 3 (VS Code) + 10"],
  ["Put it on a server", "Above + 11"],
], [4000, 5360]);

// ================================================================== 2
H1("2. Before you start");
H2("2.1 Requirements");
Bul("Windows 10 (22H2) or Windows 11, 64-bit, with administrator rights to install programs.",
    "About 15 GB free disk space if you install Visual Studio; about 3 GB without it.",
    "Internet access to `api.nuget.org` (.NET packages) and `registry.npmjs.org` (Angular packages) while building.",
    "SQL Server 2016 or newer (Express is fine) for the report history. The app also runs without it; only Save to history and the History tab need it.",
    "An OpenAI API key (optional) for Ask AI. Without a key, a built-in summary is shown.");
H2("2.2 Open PowerShell");
P("Most steps use PowerShell. Press the **Windows** key, type **PowerShell** and open **Windows PowerShell**. For installs, right-click it and choose **Run as administrator** when a step says so.");
Note("After you install a tool, close PowerShell and open a new window. A window that was already open does not see the new command (you get \"The term 'node' is not recognized\"). In the same window you can also add the folder to the path, for example `$env:Path += \";C:\\Program Files\\nodejs\"`.");
H2("2.3 About the solution folder");
P("The solution is in:");
Code(["C:\\Users\\ablak\\MorrisAutoGroup Dropbox\\Alexander Blake\\MorrisUniversalAutoGroup\\ara\\ara\\Ange\\projects\\ara\\",
      "  Titanium Intelligent Solution\\Titanium Analytics\\C#.Net8"]);
P("In this manual it is called **the solution folder**. Two things about this location matter:");
Bul("**It is in Dropbox.** Build folders (`node_modules`, `bin`, `obj`) contain thousands of files that Dropbox would sync. Step 6.1 marks `node_modules` as ignored; do the same for `bin` and `obj` if Dropbox becomes slow (chapter 13).",
    "**The name contains #** (`C#.Net8`). Building and running work. Two Angular commands do not: anything started with `npx`, and the Angular unit tests. This manual always uses the `npm run …` form that works. To run the Angular unit tests, rename the folder to a name without # (for example `CSharp.Net8`); nothing in the solution depends on the name.");

// ================================================================== 3
H1("3. Install the tools");
P("Install the tools with **winget**, the Windows package manager. Each section says how to check that the tool works.");
H2("3.1 Check winget");
Steps(["Open PowerShell and type:", "winget --version"],
      "If a version number appears (for example v1.9…), continue with 3.2.",
      "If it is not found, open **Microsoft Store**, search for **App Installer**, click **Update** (or **Get**), then open a new PowerShell window. If you cannot use winget, every tool below also has a normal installer on its website.");
H2("3.2 .NET 8 SDK (required)");
P("The SDK builds and runs the C# projects. Visual Studio (3.5) also installs it, but installing it on its own makes `dotnet` available in every PowerShell window.");
Steps(["Install:", "winget install Microsoft.DotNet.SDK.8 --accept-source-agreements --accept-package-agreements"],
      "Close PowerShell and open a new window.",
      ["Check – the list must contain a line starting with 8.0:", "dotnet --list-sdks"]);
Note("Without winget: download the **.NET 8.0 SDK** (x64) from https://dotnet.microsoft.com/download/dotnet/8.0 and run it.");
Warn(".NET 8 reached end of support on November 10, 2026 (no more security updates). The app is built for .NET 8 and runs on it, but plan the move to .NET 10, the current long-term version (12.3).");
H2("3.3 Node.js LTS (required to build the Angular app)");
Steps(["Install:", "winget install OpenJS.NodeJS.LTS --accept-source-agreements --accept-package-agreements"],
      "Close PowerShell and open a new window.",
      ["Check – it must show v22.12 or newer (v24 and v26 are fine):", { code: ["node --version", "npm --version"] }],
      ["If `node` is still not recognized, check whether it is installed and add it to this window:", { code: [
        "Test-Path \"C:\\Program Files\\nodejs\\node.exe\"     # True = installed",
        "$env:Path += \";C:\\Program Files\\nodejs\""] }]);
Note("Without winget: download the **LTS** Windows installer (.msi) from https://nodejs.org, keep **Add to PATH** ticked.");
H2("3.4 Git (optional)");
P("Only needed if you keep the code in a Git repository (recommended).");
Code(["winget install Git.Git"]);
H2("3.5 Visual Studio (for working on the code)");
P("Use Visual Studio 2022 version 17.10 or newer, or Visual Studio 2026. The Community edition is free for individuals and small teams; your organization may need Professional.");
Steps(["Install the installer (or download it from https://visualstudio.microsoft.com):", "winget install Microsoft.VisualStudio.2022.Community"],
      "Open **Visual Studio Installer** from the Start menu. Click **Modify** next to your Visual Studio.",
      ["On the **Workloads** tab tick:", { bullets: [
        "**ASP.NET and web development** – C#, ASP.NET Core and the .NET 8 SDK.",
        "**Node.js development** – lets Visual Studio open and run the Angular project.",
        "**Data storage and processing** (optional) – SQL Server tools inside Visual Studio."] }],
      "Click **Modify** (bottom right) and wait for the install to finish. Restart the PC if asked.",
      "Start Visual Studio and sign in with your Microsoft account (the Community edition asks for this after 30 days).");
H2("3.6 VS Code (for working on the code)");
Steps(["Install:", "winget install Microsoft.VisualStudioCode"],
      "Close PowerShell and open a new window.",
      ["Install the extensions this solution uses:", { code: [
        "code --install-extension ms-dotnettools.csdevkit",
        "code --install-extension ms-dotnettools.csharp",
        "code --install-extension angular.ng-template",
        "code --install-extension ms-mssql.mssql",
        "code --install-extension esbenp.prettier-vscode",
        "code --install-extension editorconfig.editorconfig"] }],
      "Or: open the solution folder in VS Code (chapter 10) and click **Install All** when VS Code offers the recommended extensions.");
Tbl(["Extension", "What it does"], [
  ["C# Dev Kit + C#", "Edit, build, debug and test the C# projects; Solution Explorer in VS Code"],
  ["Angular Language Service", "Autocomplete and error checking in the Angular HTML templates"],
  ["SQL Server (mssql)", "Connect to PBI_Projects and run queries without SSMS"],
  ["Prettier, EditorConfig", "Consistent formatting"],
], [3000, 6360]);
H2("3.7 SQL Server and SSMS (only if not installed yet)");
P("Your PC already has the SQL Server that the Python app uses (`localhost`, database `PBI_Projects`). Skip this section on that PC. On a new PC:");
Steps(["Install SQL Server Express (or Developer edition):", "winget install Microsoft.SQLServer.2022.Express"],
      "Note the instance name the installer shows: usually **SQLEXPRESS**, which you then address as `.\\SQLEXPRESS`; a default instance is `localhost`.",
      ["Install SQL Server Management Studio (SSMS) to run the database scripts. Download it from https://aka.ms/ssms, or:", "winget install Microsoft.SQLServerManagementStudio"]);
H2("3.8 Python (optional)");
P("Only needed to compare the .NET results with the Python app again (chapter 7.4). The Python app already has its own `.venv`, so on your PC nothing has to be installed.");

// ================================================================== 4
H1("4. Set up the history database");
P("The report history keeps every saved analysis (scenario), the original file, the results and the reports in SQL Server. The .NET app uses exactly the same tables, views and stored procedures as the Python app.");
H2("4.1 On your PC: use the existing database");
P("The Python app already created `PBI_Projects` on `localhost`. Nothing has to be created. Check that it is up to date:");
Steps("Open **SSMS**, connect to **localhost** with **Windows Authentication**.",
      ["Open a **New Query** and run:", { code: [
        "USE PBI_Projects;",
        "SELECT COL_LENGTH('ta.AnalysisResult', 'OutsideTemperature') AS Schema12,",
        "       (SELECT COUNT(*) FROM ta.AnalysisRun) AS SavedRuns;"] }],
      "**Schema12** shows a number: the database has schema version 1.2 (current). **NULL**: run the script in 4.2 step 4 once; it upgrades the database in place and keeps all saved runs.",
      "**SavedRuns** is the number of runs saved by the Python app. They appear in the History tab of the .NET app too.");
H2("4.2 On a new PC: create the database");
P("In SSMS, open each file (**File > Open > File**), make sure the connection at the top is your server, and press **F5**. All scripts are safe to run again.");
Steps("`database\\sql\\00_create_database.sql` – creates `PBI_Projects` (compatibility level 130+, needed for JSON).",
      "`database\\sql\\01_create_schemas.sql` – creates the schemas `ta` (history) and `stg` (staging).",
      "Open `database\\tables\\titanium_analytics_history.sql`. Its `USE` line at the top must name your database (`USE PBI_Projects;`).",
      "Run `database\\tables\\titanium_analytics_history.sql` – creates (or upgrades) all tables, views and procedures.",
      "Check: `database\\sql\\05_verify_history_v1_2.sql` – read-only; PART 1 must show **OK** for every item.");
Note("Another database name? Change `PBI_Projects` in the scripts' USE lines AND in `[history] database` in config.local.ini (chapter 5).");
H2("4.3 Permissions");
P("With `auth = windows` the app signs in to SQL Server as the Windows user who runs it. On your own PC that is you, and you already have access. When the app runs under another account (a server, IIS, a service), that account needs access:");
Code(["USE PBI_Projects;",
      "CREATE LOGIN [DOMAIN\\AccountName] FROM WINDOWS;           -- at server level, once",
      "CREATE USER  [DOMAIN\\AccountName] FOR LOGIN [DOMAIN\\AccountName];",
      "ALTER ROLE db_datareader ADD MEMBER [DOMAIN\\AccountName];",
      "ALTER ROLE db_datawriter ADD MEMBER [DOMAIN\\AccountName];",
      "GRANT EXECUTE ON SCHEMA::ta TO [DOMAIN\\AccountName];      -- the load procedures"]);
P("For an IIS site the account is `IIS APPPOOL\\<app pool name>`. With SQL logins instead, set `auth = sql`, `username` and `password` in `[history]`.");

// ================================================================== 5
H1("5. Settings");
H2("5.1 Two settings files");
P("The app reads `config.ini` first, then `config.local.ini` on top of it; a value in the local file wins. Environment variables win over both. The files are in the solution folder (or in the folder given by the environment variable `APP_ROOT`).");
Tbl(["File", "Holds", "Shared?"], [
  ["config.ini", "Analysis defaults (K_E, window, max time gap…), OpenAI model, upload limits, chart style. Nothing secret.", "Yes – in Git, published with the app"],
  ["config.local.ini", "Secrets and this PC's settings: login password, secret key, OpenAI key, SQL Server, email.", "No – in .gitignore, never published"],
], [2000, 5160, 2200]);
P("The section and key names are the same as in the Python app, so a Python `config.local.ini` can be copied as it is.");
H2("5.2 Create config.local.ini");
P("On your PC this file already exists with your values. On a new PC:");
Steps(["In the solution folder, copy the example:", "Copy-Item config.local.ini.example config.local.ini"],
      ["Open it in Notepad or VS Code and fill in the sections below:", "notepad config.local.ini"]);
Code([
  "[app]",
  "mode = local                     ; local = no login (this PC); server = login required",
  "",
  "[server]",
  "password = <login password>",
  "secret_key = <random text, at least 16 characters>",
  "domain =                         ; empty for http://127.0.0.1 testing",
  "secure_cookies = false           ; true on a server with https",
  "session_hours = 12",
  "",
  "[openai]",
  "api_key = sk-...                 ; empty = built-in answers",
  "model = gpt-4.1-mini",
  "",
  "[history]",
  "server = localhost               ; as in SSMS: localhost, .\\SQLEXPRESS, PCNAME\\SQLEXPRESS",
  "database = PBI_Projects",
  "auth = windows",
  "enabled = true",
  "auto_save = false                ; false = only when you click Save to history",
  "",
  "[email]",
  "enabled = true",
  "smtp_server = mail.example.com",
  "smtp_port = 587",
  "security = starttls",
  "smtp_user = you@example.com",
  "smtp_password = <password>",
  "from_email = you@example.com",
  "to_email = a@example.com, b@example.com",
  "cc_email =",
  "allow_typed_recipients = false",
  "allowed_domains ="]);
Warn("With `mode = server` the app refuses to start until `password` and a `secret_key` of at least 16 characters are set. That is on purpose: it is never online without a login.");
H2("5.3 Differences from the Python settings");
Bul("**SQL Server:** .NET connects with Microsoft.Data.SqlClient, not ODBC. `[history] dsn` and `driver` are not used; use `server`. A full connection string can be given as `[history] connection_string`.",
    "**Email:** use port 587 with `security = starttls`. Port 465 (implicit SSL) is not supported by .NET's mail client.",
    "**Azure OpenAI (new, optional):** `[openai] provider = azure`, `endpoint = https://NAME.openai.azure.com`, `deployment = <deployment name>`, `api_version = 2024-10-21`.",
    "**Not used yet:** `[reports] chart_style`, `[source]`, `[influx]`, `[scylla]`, `[converter]` – for features that are not in the .NET version yet (Appendix C). `[reports] output_folder` is used: in local mode a copy of every report is saved there.");
H2("5.4 Keep secrets safe");
Bul("Never put passwords or keys in `config.ini`; only in `config.local.ini` or environment variables.",
    "A line that starts with `;` is a comment but is still readable by anyone who opens the file. Delete old commented-out passwords instead of leaving them.",
    "On a server you can use environment variables instead of the file: `APP_MODE`, `APP_PASSWORD`, `APP_SECRET_KEY`, `OPENAI_API_KEY`, `TAL_HISTORY_SERVER`, `TAL_HISTORY_DATABASE`, `TAL_HISTORY_USER`, `TAL_HISTORY_PASSWORD`, `APP_SMTP_PASSWORD`.");

// ================================================================== 6
H1("6. Build the Angular app");
P("A built copy is already in `src\\TitaniumAnalytics.Web\\wwwroot\\ui`, so the app works without this chapter. Build again after any change to the Angular code, and once on a new PC to check that everything is installed.");
H2("6.1 Build");
Steps(["Go to the Angular folder (one line):", "cd \"<solution folder>\\src\\titanium-analytics-ui\""],
      ["First time only – keep the Angular packages (about 300 MB) out of Dropbox sync:", { code: [
        "New-Item -ItemType Directory node_modules -Force | Out-Null",
        "Set-Content -Path node_modules -Stream com.dropbox.ignored -Value 1"] }],
      ["Download the packages (first time and after a package update, 1–2 minutes):", "npm ci"],
      ["Build:", "npm run build"],
      "It worked when it ends with **Application bundle generation complete** and **Output location: …\\TitaniumAnalytics.Web\\wwwroot\\ui**.");
H2("6.2 Messages you can ignore");
Bul("**npm warn install-scripts … not yet covered by allowScripts** – newer npm asks before packages run setup scripts. The build works without them. To silence one: `npm install-scripts approve esbuild`.",
    "**Would you like to share pseudonymous usage data…** – the Angular CLI asks once. To turn it off later: `npm run ng -- analytics disable`.",
    "**Node.js version … is not supported** (yellow) – only a warning; the build continues.");
H2("6.3 Other Angular commands");
Tbl(["Command (in src\\titanium-analytics-ui)", "What it does"], [
  ["npm run serve", "Dev server on http://localhost:4200 with live reload (needs the .NET app running)"],
  ["npm run build", "Builds into the .NET app's wwwroot\\ui"],
  ["npm run test:ci", "Angular unit tests (needs a folder name without #, see 2.3)"],
  ["npm run ng -- <command>", "Any Angular CLI command; use this instead of npx ng"],
], [4200, 5160]);

// ================================================================== 7
H1("7. Build and test the .NET solution");
H2("7.1 Build");
Steps(["Go to the solution folder:", "cd \"<solution folder>\""],
      ["Download the .NET packages and build everything:", "dotnet build TitaniumAnalytics.sln"],
      "It worked when it ends with **Build succeeded** and **0 Error(s)**. The first build downloads the packages from nuget.org (SQL Server driver, xUnit).");
Note("`dotnet build` of the whole solution also loads the Angular project file (`titanium-analytics-ui.esproj`), which needs the Visual Studio JavaScript SDK from nuget.org. If that step fails on a PC without internet, build the web project only: `dotnet build src\\TitaniumAnalytics.Web`.");
H2("7.2 Test");
Code(["dotnet test tests\\TitaniumAnalytics.Tests"]);
P("Expected: **Passed! – Failed: 0, Passed: 25**. The tests include every cell of the Python app's results for all six baseline methods, so a pass means the .NET engine still gives exactly the Python numbers.");
H2("7.3 What the solution contains");
Tbl(["Project", "Packages it downloads"], [
  ["TitaniumAnalytics.Core", "none"],
  ["TitaniumAnalytics.AI", "none (uses HttpClient)"],
  ["TitaniumAnalytics.Data", "Microsoft.Data.SqlClient"],
  ["TitaniumAnalytics.Web", "none beyond ASP.NET Core"],
  ["TitaniumAnalytics.Tests", "xunit, xunit.runner.visualstudio, Microsoft.NET.Test.Sdk"],
  ["ParityCheck (tools)", "none"],
  ["titanium-analytics-ui.esproj", "Microsoft.VisualStudio.JavaScript.Sdk (Visual Studio only)"],
], [4200, 5160]);
H2("7.4 Compare with the Python app again (optional)");
P("Use this after changing the engine, or with new data files, to prove the .NET results are still the Python results.");
Steps(["Write the Python reference results (from the Python app folder, with its own Python):", { code: [
        "cd \"<…>\\Titanium Analytics\\working\\extreme_analytics_lab\"",
        ".venv\\Scripts\\python.exe \"..\\..\\C#.Net8\\tools\\make_reference.py\" \"..\\..\\C#.Net8\\tools\\reference\""] }],
      ["Compare:", { code: [
        "cd \"..\\..\\C#.Net8\"",
        "dotnet run --project tools\\ParityCheck -- tools\\reference ..\\working\\extreme_analytics_lab"] }],
      "Expected last line: **N of N checks passed.**");

// ================================================================== 8
H1("8. Run the app");
H2("8.1 The quick way: start.ps1");
Steps(["In the solution folder:", ".\\start.ps1"],
      "It builds the Angular app if it is missing, opens the browser at http://127.0.0.1:5100 and starts the app. Keep the PowerShell window open; closing it (or Ctrl+C) stops the app.",
      ["If PowerShell says running scripts is disabled:", "powershell -ExecutionPolicy Bypass -File .\\start.ps1"]);
H2("8.2 With dotnet run");
Code(["dotnet run --project src\\TitaniumAnalytics.Web"]);
Bul("Wait for **Now listening on: http://127.0.0.1:5100**, then open that address yourself – `dotnet run` does not open the browser.",
    "`dotnet run` uses the **local** launch profile, which switches the login off for testing. To use `[app] mode` from config.local.ini (for example the login), add `--no-launch-profile`.");
H2("8.3 First use");
Steps("Open http://127.0.0.1:5100. In server mode, sign in with your password.",
      "**1 Data file:** click **Choose a .csv, .xlsx or .xlsm file** and pick a sensor export.",
      "**2 Series:** check the timestamp and value columns. For files with several sites or sensors, pick one, or **All** to analyse each on its own. From / To limit the period.",
      "**3 Parameters:** choose the baseline method; **Show all parameters** shows every setting. The defaults come from `[defaults]` in config.ini.",
      "Click **Analyze**. The summary tiles, the chart (drag to zoom, double-click to see all) and the data listing appear.",
      "**Ask AI:** type a question, for example \"When was it most often above its normal range?\"",
      "**Save to history:** saves the run in PBI_Projects. The **History** tab lists all saved runs, from the Python and the .NET app.",
      "**About** shows the mode, the settings files read, the AI and history status, and what is not in .NET yet.",
      "**Classic page** opens the original page. Its buttons for features not ported yet answer \"not in the .NET version yet\".");

// ================================================================== 9
H1("9. Working in Visual Studio");
H2("9.1 Open and run");
Steps("Start Visual Studio, **File > Open > Project/Solution**, choose `TitaniumAnalytics.sln` in the solution folder.",
      "Wait until the status bar says **Ready** (Visual Studio downloads the NuGet packages automatically).",
      "In **Solution Explorer**, right-click **TitaniumAnalytics.Web** > **Set as Startup Project**.",
      ["In the toolbar, next to the green Start (play) button, choose a launch profile:", { bullets: [
        "**TitaniumAnalytics (local)** – no login, for testing.",
        "**TitaniumAnalytics (server mode, login)** – asks for the password."] }],
      "Press **F5** (with debugger, breakpoints work) or **Ctrl+F5** (without). The browser opens at http://127.0.0.1:5100.");
H2("9.2 API and Angular together (live reload)");
Steps("Right-click the **solution** > **Configure Startup Projects…**.",
      "Choose **Multiple startup projects**; set **TitaniumAnalytics.Web** and **titanium-analytics-ui** to **Start**; click **OK**.",
      "Press **F5**. Both start; work at http://localhost:4200, which reloads when you save an Angular file.",
      "When the Angular work is done, run `npm run build` (6.1) so the app on port 5100 and the published app show your changes.");
Warn("Do not start **titanium-analytics-ui** alone: the screens open but every button fails, because the data comes from the .NET app.");
H2("9.3 Tests, database, packages");
Bul("**Test > Test Explorer > Run All** runs the 25 C# tests.",
    "**View > SQL Server Object Explorer** (with the Data storage workload) connects to localhost / PBI_Projects.",
    "**Tools > NuGet Package Manager > Manage NuGet Packages for Solution > Updates** shows package updates (chapter 12).",
    "If **titanium-analytics-ui** shows **(unloaded)**, the Node.js development workload is missing (3.5). The rest of the solution still works.");

// ================================================================== 10
H1("10. Working in VS Code");
H2("10.1 Open the solution");
Steps("**File > Open Folder…** and choose the solution folder (the one with `TitaniumAnalytics.sln`).",
      "Click **Install All** when VS Code offers the recommended extensions (or install them as in 3.6).",
      "Wait until **C# Dev Kit** has loaded the solution (Solution Explorer appears in the Explorer panel).");
H2("10.2 Run and debug (F5)");
P("Open the **Run and Debug** panel (Ctrl+Shift+D), choose a configuration and press **F5**:");
Tbl(["Configuration", "Starts", "Open"], [
  ["API + pages (ASP.NET Core)", "The .NET app (with the built Angular app)", "http://127.0.0.1:5100 (opens itself)"],
  ["Full stack: API + Angular", "The .NET app and the Angular dev server", "http://localhost:4200 in Chrome, live reload"],
  ["Angular (ng serve, Chrome)", "Only the Angular dev server", "Needs the .NET app already running"],
], [3000, 3400, 2960]);
Note("These configurations use `[app] mode` from config.local.ini. To skip the login while developing, add `\"APP_MODE\": \"local\"` to the `env` line of \"API + pages\" in `.vscode\\launch.json`.");
H2("10.3 Tasks");
P("**Terminal > Run Task…**:");
Tbl(["Task", "What it does"], [
  ["build: .NET", "Builds the .NET app (also Ctrl+Shift+B)"],
  ["test: .NET", "Runs the 25 C# tests"],
  ["angular: install", "npm ci – downloads the Angular packages"],
  ["angular: build", "Builds the Angular app into wwwroot\\ui"],
  ["angular: serve", "Starts the Angular dev server"],
  ["angular: test", "Angular unit tests (folder name without #)"],
  ["parity: engine vs Python", "Runs the comparison of 7.4 (asks for the Python app folder)"],
  ["publish: Windows server (folder)", "dotnet publish into .\\publish"],
], [3600, 5760]);
H2("10.4 Editing the Angular screens");
P("Start **Full stack: API + Angular**, work at http://localhost:4200, and save – the page reloads. The files are in `src\\titanium-analytics-ui\\src\\app\\`:");
Tbl(["File", "What it is"], [
  ["app.html / app.scss", "Header and tabs"],
  ["app.routes.ts", "Which page each address shows"],
  ["analysis\\analysis.html / .ts / .scss", "The Analysis page: steps 1–4, results, Ask AI, listing"],
  ["shared\\series-chart.ts", "The chart (zoom, tooltip, outside temperature line)"],
  ["shared\\data-table.ts", "The data listing (filters, paging, CSV download)"],
  ["history\\history.ts", "History tab"],
  ["status\\status.ts", "About tab"],
  ["core\\api.service.ts / models.ts", "Calls to the .NET /api and the shapes of its answers"],
  ["src\\styles.scss", "Colours and fonts used everywhere"],
], [3900, 5460]);
P("When done, run the task **angular: build** so the app on port 5100 and the published app include your changes.");
H2("10.5 The database in VS Code");
Steps("Open the **SQL Server** panel (mssql extension) and click **Add Connection**.",
      "Server: **localhost**; Database: **PBI_Projects**; Authentication: **Windows Authentication**.",
      "Right-click the connection > **New Query** to run queries, for example `SELECT TOP 20 * FROM ta.AnalysisRun ORDER BY AnalysisRunId DESC;`");

// ================================================================== 11
H1("11. Publish to a server");
H2("11.1 Make the publish folder");
Steps(["In the solution folder (builds, tests, then publishes the .NET and Angular apps):", ".\\build.ps1"],
      "The result is in `publish\\`: `TitaniumAnalytics.Web.exe` and its files, `wwwroot` (Angular and classic page), `Templates` and `config.ini`.",
      "Copy the `publish` folder to the server, for example to `C:\\Apps\\TitaniumAnalytics`.",
      "On the server, create `config.local.ini` next to `config.ini` (chapter 5) with `mode = server`, `password`, `secret_key`, `[history]` and, for https, `domain` and `secure_cookies = true`.");
H2("11.2 Host it in IIS");
Steps(["On the server, install the ASP.NET Core 8 Hosting Bundle (as administrator), then restart IIS:", { code: [
        "winget install Microsoft.DotNet.HostingBundle.8",
        "iisreset"] }],
      "In **IIS Manager**: **Application Pools > Add Application Pool**; name `TitaniumAnalytics`, .NET CLR version **No Managed Code**.",
      "**Sites > Add Website**: physical path `C:\\Apps\\TitaniumAnalytics`, the app pool above, your host name and port (https with a certificate is recommended).",
      "Give the app pool account write access to the folder's `uploads` and `logs` folders (they are created on first use) and SQL Server access (4.3: `IIS APPPOOL\\TitaniumAnalytics`).",
      "Open the site. You should see the sign-in page. `/healthz` answers **ok** without signing in.");
H2("11.3 Or run it as a program / service");
Code(["cd C:\\Apps\\TitaniumAnalytics",
      ".\\TitaniumAnalytics.Web.exe --urls http://0.0.0.0:5100"]);
P("Open port 5100 in Windows Firewall for other PCs. To run it at start-up, create a Windows service (`sc.exe create TitaniumAnalytics binPath= \"C:\\Apps\\TitaniumAnalytics\\TitaniumAnalytics.Web.exe --urls http://0.0.0.0:5100\"`) or a Task Scheduler task that runs at start-up.");
H2("11.4 Updating the server");
Steps("Run `.\\build.ps1` again on your PC.",
      "On the server, stop the site (or the service).",
      "Copy the new `publish` folder over the old one, **except** `config.local.ini`, `uploads` and `logs` – keep those.",
      "Start the site again and check **About** for the version.");

// ================================================================== 12
H1("12. Keeping everything up to date");
P("Update one thing at a time, then build and run the tests (7.1, 7.2, 6.1). If something breaks, you know what caused it.");
H2("12.1 See and install updates with winget");
Code(["winget upgrade                                   # lists what has updates",
      "winget upgrade Microsoft.DotNet.SDK.8            # .NET 8 security / bug-fix updates",
      "winget upgrade OpenJS.NodeJS.LTS                 # Node.js LTS",
      "winget upgrade Microsoft.VisualStudioCode",
      "winget upgrade --all                             # everything at once"]);
H2("12.2 .NET 8 updates");
Bul("Microsoft releases .NET 8 patches (8.0.x) about once a month, usually with security fixes. Install them with `winget upgrade Microsoft.DotNet.SDK.8` or through Visual Studio updates; on a server also update the Hosting Bundle.",
    "Check what is installed: `dotnet --list-sdks` and `dotnet --list-runtimes`.",
    "Microsoft ended support for .NET 8 on **November 10, 2026**: there are no more security updates for it. The app keeps running, but move to .NET 10 (supported until November 2028) soon – see 12.3.");
H2("12.3 Move to .NET 10");
Steps(["Install the .NET 10 SDK (it also builds .NET 8 projects, so nothing breaks while you switch):", "winget install Microsoft.DotNet.SDK.10"],
      "Update Visual Studio (12.4): .NET 10 needs Visual Studio 2026, or 2022 17.14 or newer.",
      "In the solution folder open `Directory.Build.props` and change `<TargetFramework>net8.0</TargetFramework>` to `<TargetFramework>net10.0</TargetFramework>`.",
      "Update the NuGet packages (12.6), then `dotnet build TitaniumAnalytics.sln` and `dotnet test tests\\TitaniumAnalytics.Tests` – all 25 tests must pass.",
      "On a server, install the .NET 10 Hosting Bundle (`winget install Microsoft.DotNet.HostingBundle.10`) and publish again (chapter 11).");
H2("12.4 Visual Studio updates");
Steps("In Visual Studio: **Help > Check for Updates**, or open **Visual Studio Installer** and click **Update**.",
      "Close Visual Studio before the update runs.",
      "Afterwards, open the solution and run the tests (**Test > Run All Tests**).");
H2("12.5 VS Code and extension updates");
Bul("VS Code updates itself; restart it when it shows the update notice. To check by hand: **Help > Check for Updates** (or `winget upgrade Microsoft.VisualStudioCode`).",
    "Extensions also update automatically. To check: open **Extensions** (Ctrl+Shift+X), click **…** > **Check for Extension Updates**, then **Update All**.",
    "From the command line: `code --update-extensions`.");
H2("12.6 .NET packages (NuGet)");
Code(["cd \"<solution folder>\"",
      "dotnet list package --outdated                   # shows newer versions",
      "dotnet add src\\TitaniumAnalytics.Data package Microsoft.Data.SqlClient      # newest version",
      "dotnet build TitaniumAnalytics.sln",
      "dotnet test tests\\TitaniumAnalytics.Tests"]);
P("In Visual Studio: **Tools > NuGet Package Manager > Manage NuGet Packages for Solution > Updates**. Update the Visual Studio JavaScript SDK by changing the version in the first line of `src\\titanium-analytics-ui\\titanium-analytics-ui.esproj`.");
H2("12.7 Angular and npm packages");
Code(["cd \"<solution folder>\\src\\titanium-analytics-ui\"",
      "npm outdated                                     # shows newer versions",
      "npm run ng -- update                             # what Angular can update",
      "npm run ng -- update @angular/core @angular/cli  # update Angular (one major version at a time)",
      "npm run build"]);
Note("Angular releases a major version about every six months. Update one major version at a time and follow the steps at https://angular.dev/update-guide. Commit (or copy) the folder before updating so you can go back.");
H2("12.8 Node.js updates");
P("Use an LTS (even-numbered) Node.js version. `winget upgrade OpenJS.NodeJS.LTS` installs the newest LTS. After a Node.js update, run `npm ci` and `npm run build` in the Angular folder.");
H2("12.9 SQL Server and the database");
Bul("Install SQL Server cumulative updates through Windows Update (Microsoft Update for other products must be on) or from Microsoft.",
    "When a new version of the app brings a new database script, run it as in 4.2; the scripts upgrade the database in place and keep saved runs. Back up first: in SSMS right-click **PBI_Projects > Tasks > Back Up…**.");
H2("12.10 Updating the app itself");
P("When you receive a new version of the solution, replace the files in the solution folder, **except** `config.local.ini` and `uploads`. Then: `npm ci` and `npm run build` (6.1), `dotnet build` and `dotnet test` (7.1, 7.2), and run any new database script (4.2).");

// ================================================================== 13
H1("13. Troubleshooting");
Tbl(["Problem", "Cause and fix"], [
  ["The term 'node' (or 'npm', 'dotnet') is not recognized", "Not installed, or this PowerShell window was open before the install. Install (chapter 3), then open a new window, or add the folder: `$env:Path += \";C:\\Program Files\\nodejs\"` (or `C:\\Program Files\\dotnet`)."],
  ["The page does not open after dotnet run", "dotnet run does not open a browser. Keep the window open and open http://127.0.0.1:5100 yourself (http, not https)."],
  ["The app stops at once: Server mode is on but the app is missing…", "`mode = server` needs `[server] password` and a `secret_key` of 16+ characters in config.local.ini, or set `mode = local`."],
  ["Signed in, but the sign-in page comes back", "On plain http set `secure_cookies = false` and leave `domain` empty. On a server use https with `secure_cookies = true`."],
  ["Too many attempts. Try again in … minutes", "5 wrong passwords lock that computer out for 5 minutes. Wait, or restart the app."],
  ["History: Could not connect / login failed", "Check `[history] server` (as shown in SSMS; a named instance is `.\\SQLEXPRESS`), that SQL Server is running (services.msc), and that the Windows account has access (4.3)."],
  ["History: This build has no SQL Server support", "The app was built with OfflineBuild=true. Build normally: `dotnet build TitaniumAnalytics.sln`."],
  ["History tab: switched off", "`[history] enabled = true` in config.local.ini."],
  ["npx … could not determine executable to run", "The # in the folder name. Use `npm run ng -- <command>` instead of `npx ng <command>`."],
  ["Angular tests: Cannot find module 'C:\\…\\C'", "The # in the folder name. Rename the folder to one without # (for example CSharp.Net8) to run `npm run test:ci`."],
  ["npm warn install-scripts …", "Harmless; see 6.2."],
  ["Port 5100 is already in use", "Another copy is running (close it), or change `[app] port` in config.local.ini. Find it: `netstat -ano | findstr :5100`."],
  ["Ask AI gives a built-in answer", "No `[openai] api_key`, or OpenAI refused it (the answer's note says why: wrong key, no credit left, rate limit)."],
  ["Email: security = ssl (port 465) is not supported", "Use `smtp_port = 587` and `security = starttls`."],
  ["Email: Not on the recipients list", "Only to_email / cc_email addresses are allowed, unless `allow_typed_recipients = true` (and the domain is in `allowed_domains`)."],
  ["A button says: not in the .NET version yet", "That feature is not ported yet (Appendix C). Use the Python app for it."],
  ["Dropbox is slow / syncs thousands of files", "Mark build folders as ignored, for example in the Angular folder: `Set-Content -Path node_modules -Stream com.dropbox.ignored -Value 1`; the same for each project's `bin` and `obj`."],
  ["Visual Studio: titanium-analytics-ui (unloaded)", "Install the Node.js development workload (3.5). The rest works without it."],
  ["dotnet build fails at titanium-analytics-ui.esproj", "No internet to nuget.org for the JavaScript SDK. Build the web project only: `dotnet build src\\TitaniumAnalytics.Web`."],
], [3300, 6060]);

// ================================================================== appendices
H1("Appendix A – Command summary");
Tbl(["Where", "Command", "Purpose"], [
  ["Solution folder", ".\\start.ps1", "Build Angular if needed, open the browser, start the app"],
  ["Solution folder", "dotnet build TitaniumAnalytics.sln", "Build all .NET projects"],
  ["Solution folder", "dotnet test tests\\TitaniumAnalytics.Tests", "Run the 25 tests"],
  ["Solution folder", "dotnet run --project src\\TitaniumAnalytics.Web", "Start the app (local profile, no login)"],
  ["Solution folder", "dotnet run --project src\\TitaniumAnalytics.Web --no-launch-profile", "Start the app with the settings' mode"],
  ["Solution folder", ".\\build.ps1", "Build, test and publish to .\\publish"],
  ["Angular folder", "npm ci", "Download the Angular packages"],
  ["Angular folder", "npm run build", "Build the Angular app"],
  ["Angular folder", "npm run serve", "Dev server on port 4200"],
  ["Any", "winget upgrade --all", "Update the installed tools"],
], [1800, 4500, 3060]);
H1nb("Appendix B – Files and folders");
Tbl(["Path (in the solution folder)", "What it is"], [
  ["TitaniumAnalytics.sln", "The solution (Visual Studio, VS Code, dotnet)"],
  ["config.ini / config.local.ini", "Settings (chapter 5)"],
  ["start.ps1 / build.ps1", "Start; build-test-publish"],
  ["README.md / PORTING_STATUS.md", "Short guide; what is ported and what is not"],
  [".vscode\\", "VS Code launch configurations, tasks, extensions"],
  ["src\\TitaniumAnalytics.Web\\Properties\\launchSettings.json", "Visual Studio / dotnet run launch profiles"],
  ["src\\TitaniumAnalytics.Web\\wwwroot\\ui\\", "The built Angular app (made by npm run build)"],
  ["uploads\\", "Uploaded files (made on first upload)"],
  ["logs\\email.log", "Every email sent or failed"],
  ["database\\", "SQL scripts (chapter 4)"],
  ["tools\\", "ParityCheck, make_reference.py, api_parity.py, reference results"],
], [4700, 4660]);
H1nb("Appendix C – Not in the .NET version yet");
P("These features of the Python app answer \"not in the .NET version yet\" for now. Use the Python app for them.");
Bul("3D charts (the chart explorer's View 3D button; reports always use 2D charts)",
    "Live system (InfluxDB and ScyllaDB)",
    "File converter (Utility tab)",
    "History tab report and summary chart; saving a report to history from the History tab");
P("All reports are in the .NET version: Generate report & chart, the statistical report as Word / Excel, the AI results report, due diligence, the application evaluation, the trends report and the questions document, with Open in Word, Save as, Download, Print and Email. Their charts are native Word / Excel charts that you can edit in Office.");
P("PORTING_STATUS.md in the solution folder lists the Python modules each one comes from.");

// ------------------------------------------------------------------ document
const doc = new Document({
  creator: "Titanium Analytics",
  title: "Titanium Analytics .NET 8 – Installation and developer setup manual",
  description: "Installation manual for the Extreme & Change Analytics Lab (.NET 8 + Angular)",
  features: { updateFields: true },
  styles: {
    default: { document: { run: { font: FONT, size: 21, color: "24313C" }, paragraph: { spacing: { line: 276 } } } },
    paragraphStyles: [
      { id: "Heading1", name: "Heading 1", basedOn: "Normal", next: "Normal", quickFormat: true,
        run: { font: FONT, size: 34, bold: true, color: INK },
        paragraph: { spacing: { before: 120, after: 200 }, keepNext: true, keepLines: true, outlineLevel: 0,
          border: { bottom: { style: BorderStyle.SINGLE, size: 12, color: BLUE, space: 6 } } } },
      { id: "Heading2", name: "Heading 2", basedOn: "Normal", next: "Normal", quickFormat: true,
        run: { font: FONT, size: 26, bold: true, color: BLUE },
        paragraph: { spacing: { before: 300, after: 120 }, keepNext: true, keepLines: true, outlineLevel: 1 } },
      { id: "Heading3", name: "Heading 3", basedOn: "Normal", next: "Normal", quickFormat: true,
        run: { font: FONT, size: 22, bold: true, color: INK },
        paragraph: { spacing: { before: 200, after: 80 }, keepNext: true, outlineLevel: 2 } },
    ],
  },
  numbering: { config: [
    { reference: "steps", levels: [{ level: 0, format: LevelFormat.DECIMAL, text: "%1.", alignment: AlignmentType.LEFT,
        style: { paragraph: { indent: { left: 360, hanging: 360 } }, run: { bold: true, color: BLUE } } }] },
    { reference: "bullets", levels: [
      { level: 0, format: LevelFormat.BULLET, text: "\u2022", alignment: AlignmentType.LEFT, style: { paragraph: { indent: { left: 360, hanging: 260 } } } },
      { level: 1, format: LevelFormat.BULLET, text: "\u2013", alignment: AlignmentType.LEFT, style: { paragraph: { indent: { left: 720, hanging: 260 } } } },
    ] },
  ] },
  sections: [{
    properties: { page: { size: { width: PAGE_W, height: 15840 }, margin: { top: MARGIN, bottom: MARGIN, left: MARGIN, right: MARGIN } }, titlePage: true },
    headers: { default: new Header({ children: [new Paragraph({ alignment: AlignmentType.RIGHT,
      children: [new TextRun({ text: "Titanium Analytics · Extreme & Change Analytics Lab (.NET 8) · Installation manual", size: 16, color: MUTED })] })] }) },
    footers: { default: new Footer({ children: [new Paragraph({ alignment: AlignmentType.CENTER,
      children: [new TextRun({ text: "Page ", size: 16, color: MUTED }), new TextRun({ children: [PageNumber.CURRENT], size: 16, color: MUTED }),
                 new TextRun({ text: " of ", size: 16, color: MUTED }), new TextRun({ children: [PageNumber.TOTAL_PAGES], size: 16, color: MUTED })] })] }) },
    children,
  }],
});
Packer.toBuffer(doc).then(b => { fs.writeFileSync(process.argv[2], b); console.log("written", b.length); });
