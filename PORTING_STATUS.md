# Porting status: Python → .NET 8

Source: `working\extreme_analytics_lab` (Flask, pandas), build 45 / v1.0.45.

## Ported and checked against the Python app

| Area | Python | .NET | How it was checked |
|---|---|---|---|
| Analysis engine: Extreme (bollinger, ewma, percentile, iqr, mad, sametime), persistence state machine, rate of change, materiality, Max time gap, "All sites" per-site analysis, result cache | `extreme_change_engine.py` | `Core/Engine` | Every cell of every row equal to Python (relative 1e-9) for all 6 methods on 4 files (CSV, Excel, 2 sensors, 2 sites). pandas' rolling algorithms (Kahan mean, Welford variance, EWMA, merge_asof) are reproduced. |
| File reading: CSV, XLSX/XLSM (own reader, no packages), units row, Date + Time → DateTime, UTC epoch order (DST safe), text numbers, group / ID / category columns, outside temperature, period filter, step 2 filters | `data_loader.py` | `Core/Data` | Same columns, rows, group lists and readings as Python. |
| Report facts (daily cycle, abnormalities, gaps, engine flags, window comparison, changes, volatility, outside temperature) | `results_facts.py` | `Core/Facts` | 265 values equal to Python, using Python's exact `round()`. |
| API: `/api/upload`, `/columns`, `/groups`, `/time_range`, `/analyze`, `/analyze/view` (large results), `/reset`, `/ask` | `routes/api.py` | `Web/Endpoints/ApiEndpoints.cs` | JSON compared field by field with the running Flask app (`tools/api_parity.py`). |
| AI: Ask AI, report wording, number guardrail, built-in wording without a key, 429 handling | `ask_ai.py`, `report_ai.py`, `ai_settings.py` | `AI` | Unit tests with a fake model. Azure OpenAI added. |
| Report history writer (Site, Sensor, SourceFile, AnalysisRun, stg + usp loads, ResultFile CSV, TimeGap, Report, ReferenceDocument; schema 1.1 and 1.2) | `history_writer.py`, `history_db.py` | `Data/HistoryWriter.cs` | Same SQL and columns as Python. **Not yet run against a real SQL Server** – please test with your PBI_Projects database. |
| History tab reader: filters, runs, months of a run | `history_reader.py` | `Data/HistoryReader.cs` | Same SQL. Not yet run against SQL Server. |
| `/api/history/status`, `save-analysis` (incl. one run per site), `filters`, `runs`, `runs/{id}/periods` | `routes/history.py` | `OtherEndpoints.cs` | |
| History report of a run (`runs/{id}/report`), summary chart of several runs (`summary-chart`), "Save report to history" (`save-report`) | `history_reader.load_table / build_report / summary_chart`, `routes/history.py` | `Data/HistoryReader.Runs.cs`, `Endpoints/HistoryReportEndpoints.cs` | Charts are SVG (`chart_svg_base64`); Download chart converts to PNG in the browser. Report building tested offline; the SQL reading not yet run against SQL Server. |
| Email: status, send-file (To/CC lists, typed addresses, domains, size limit, log) | `emailer.py`, `routes/email.py` | `Web/Services/EmailService.cs` | Port 465 (implicit SSL) not supported; use 587. |
| Server mode: login, lockout, signed form token, secure cookies, security headers, upload cleanup, Log out button, werkzeug pbkdf2 hashes | `security.py`, `server_settings.py` | `Web/Services/Security.cs` | Tested: 401 / redirect without login, wrong and right password, headers. |
| Settings: config.ini → config.local.ini → environment variables | `config.py`, `server_settings.py` | `Core/Config/IniSettings.cs` | Same files and keys. |
| Trends, forecast, early warnings, equipment health (`/api/insights`, also in Ask AI) | `trend_insights.py`, `forecasting.py`, `equipment_health.py` | `Core/Trends` | 908 values equal to Python on 20 months of data (also CSV and Excel files). |
| Trends report (`/api/insights-report`) | `trends_report.py` | `Reports/TrendsReport.cs` | Text of the Word file equal to Python's on the same data. |
| Generate report & chart (`/api/report`), statistical report as Word / Excel (`/api/report/files`) | `report_generator.py`, `stat_report_files.py` | `Reports/StatReport.cs` | Markdown identical to Python (1 and 2 sensors); Data tab equal value by value. |
| AI results report, Word and Excel (`/api/ai-report`) | `routes/ai_report.py`, `report_docx.py`, `report_xlsx.py` | `Reports/AiReportDocx.cs`, `AiReportXlsx.cs`, `ResultsFile.cs` | Word text identical; Excel tabs equal cell by cell (Summary, AI review, Trends, Data gaps, Events, Monthly metrics, Column descriptor...). |
| Due diligence (`/api/due-diligence`), application evaluation (`/api/evaluation`) | `due_diligence.py`, `app_evaluation.py` | `Reports/DueDiligence.cs`, `AppEvaluation.cs` | Independent recalculation finds 0 differences; text of both Word files equal to Python's. |
| Questions document (`/api/ask-report`), email a generated report (`/api/email/send`) | `qa_report.py`, `routes/email.py` | `Reports/QaReport.cs`, `OtherEndpoints.cs` | |
| Generated files: Download, Print, Open in Word / Excel, Save as, Open folder (`/api/ai-report/file|print|open|copy`, `open-folder`) | `routes/ai_report.py`, `print_view.py` | `Web/Services/ReportStore.cs` | Same names, tokens, 24 h keep, copy to `[reports] output_folder` in local mode. |
| Original page (HTML / JS / CSS) | `templates`, `static` | `/classic` | Served unchanged, except that the report chart comes as SVG (`app.js`: `TAL_chartSrc`, Download chart makes the PNG in the browser). |
| New: Angular app (Analysis, History, About) – Analysis and History show the full pages | – | `src/titanium-analytics-ui` | Build, unit test and a browser click-through (upload → analyze → chart → Ask AI → listing). |

## Not ported yet (the API answers HTTP 501 "not in the .NET version yet")

| Feature | Python modules | Notes for the next step |
|---|---|---|
| Live system (InfluxDB + ScyllaDB) | `services/sources/*` | InfluxDB.Client and CassandraCSharpDriver packages. |
| File converter (Utility tab) | `file_converter.py`, `routes/converter.py` | |
| 3D chart PNG of the chart explorer (`/api/chart3d`) | `charts3d.py` | |

## How the reports are written

No NuGet packages: Word and Excel files are written as Office Open XML directly (`Reports/Ooxml`).
Charts are **native Word / Excel charts** (you can edit them in Office) instead of the matplotlib pictures of the
Python app; the Print view draws the same charts as SVG. In Excel the chart data sits on a hidden sheet
"Chart data". The time-of-day heatmap of the Excel dashboard is a coloured cell grid. The 3D chart style
(`[reports] chart_style = 3d`) is not used: charts are always 2D.

## Known, intended differences

* Excel time cells stored as fractions of a day: pandas shows e.g. `17:16:40.999999999`; .NET rounds to the
  millisecond, as Excel does (`17:16:41`). The analysis numbers are the same.
* The series label of a file with several sites in one series: Python builds it from a `set`, so the site
  order changes from run to run; .NET uses the order in the file.
* `summary.max_abs_zscore` is `null` instead of `Infinity` / `NaN` (which is not valid JSON).
* "Largest steps" in the report facts: steps of exactly the same size are listed in file order (pandas' order is arbitrary).
* Results files with times like `17:16:40.999999999` (Excel fractions): pandas cannot read them after a
  plain `17:16:40` and drops those rows from the AI report; .NET keeps them.
* Events with the same materiality score on a month tab of the Excel report may be listed in another order
  (pandas' sort is not stable).
