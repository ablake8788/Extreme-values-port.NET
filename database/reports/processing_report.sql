/* ============================================================================
   processing_report.sql - what the app processed and saved, for a period
   Extreme & Change Analytics Lab (Titanium Analytics), history database PBI_Projects

   Every analysis saved with "Save to history" (or auto_save) is one run.
   For the runs in the period this shows:
     1. processing log   one row per run: file, sensor, period, readings, results, status
     2. by day           runs, readings and extremes per day
     3. by sensor        totals per site / sensor
     4. reports          reports generated (AI, statistical, due diligence, ...)
     5. problems         failed runs and files that did not load

   Set the period (and optionally a site) below, then F5. Read only - changes nothing.
   One run in detail: run_summary.sql. All columns of one run: extreme_data_export.sql.
   ============================================================================ */
USE PBI_Projects;
SET NOCOUNT ON;

DECLARE @From     DATE          = DATEADD(DAY, -30, CAST(GETDATE() AS DATE));  -- first day (NULL = from the start)
DECLARE @To       DATE          = CAST(GETDATE() AS DATE);                      -- last day, included (NULL = until now)
DECLARE @Site     NVARCHAR(200) = NULL;                                         -- e.g. N'La-Z-Boy Pickerington' (NULL = all sites)
DECLARE @TimeZone SYSNAME       = 'Eastern Standard Time';                      -- times are shown in this zone

-- the runs in the period (local times), used by every section below
IF OBJECT_ID('tempdb..#runs') IS NOT NULL DROP TABLE #runs;
SELECT ar.AnalysisRunId,
       CAST(ar.RunAtUtc AT TIME ZONE 'UTC' AT TIME ZONE @TimeZone AS DATETIME2(0)) AS RunAt,
       ar.RunBy, si.SiteName, se.EquipmentName, se.ChannelName, se.UnitSymbol,
       sf.FileName, sf.SourceType, ar.SheetName, ar.ValueColumn,
       ar.DateFrom, ar.DateTo, ar.BaselineMethod, ar.WindowSize, ar.K_E,
       ar.ReadingsInFile, ar.SkippedReadings, ar.ResultRowCount, ar.MaxGapMinutes,
       ar.Status, ar.AppBuild
INTO #runs
FROM ta.AnalysisRun AS ar
JOIN ta.SourceFile  AS sf ON sf.SourceFileId = ar.SourceFileId
JOIN ta.Sensor      AS se ON se.SensorId     = ar.SensorId
JOIN ta.Site        AS si ON si.SiteId       = se.SiteId
WHERE (@From IS NULL OR CAST(ar.RunAtUtc AT TIME ZONE 'UTC' AT TIME ZONE @TimeZone AS DATE) >= @From)
  AND (@To   IS NULL OR CAST(ar.RunAtUtc AT TIME ZONE 'UTC' AT TIME ZONE @TimeZone AS DATE) <= @To)
  AND (@Site IS NULL OR si.SiteName = @Site);

-- result counts per run (one pass over ta.AnalysisResult)
IF OBJECT_ID('tempdb..#counts') IS NOT NULL DROP TABLE #counts;
SELECT x.AnalysisRunId,
       COUNT(*)                                                          AS Analysed,
       SUM(CASE WHEN x.[State] = 'Normal' THEN 1 ELSE 0 END)             AS Normal,
       SUM(CASE WHEN x.ExtremeFlag = 1 THEN 1 ELSE 0 END)                AS Extreme,
       SUM(CASE WHEN x.ExtremeFlag = 1 AND x.ExtremeDirection = 'upper' THEN 1 ELSE 0 END) AS ExtremeHigh,
       SUM(CASE WHEN x.ExtremeFlag = 1 AND x.ExtremeDirection = 'lower' THEN 1 ELSE 0 END) AS ExtremeLow,
       SUM(CASE WHEN x.[State] LIKE 'Persistent%' THEN 1 ELSE 0 END)     AS Persistent,
       SUM(CASE WHEN x.[State] LIKE 'Confirmed%'  THEN 1 ELSE 0 END)     AS ConfirmedShift,
       SUM(CASE WHEN x.AbnormalChangeFlag = 1 THEN 1 ELSE 0 END)         AS AbnormalChange,
       SUM(CASE WHEN x.MaterialChangeFlag = 1 THEN 1 ELSE 0 END)         AS MaterialChange,
       MIN(x.ReadingTime) AS FirstReading, MAX(x.ReadingTime) AS LastReading,
       MIN(x.Value) AS MinValue, AVG(x.Value) AS AvgValue, MAX(x.Value) AS MaxValue
INTO #counts
FROM ta.AnalysisResult AS x
WHERE x.AnalysisRunId IN (SELECT AnalysisRunId FROM #runs)
GROUP BY x.AnalysisRunId;

-- 1. processing log: one row per run -----------------------------------------
SELECT r.AnalysisRunId                                   AS [Run],
       r.RunAt                                           AS [Run at],
       r.RunBy                                           AS [By],
       r.SiteName                                        AS [Site],
       r.ChannelName                                     AS [Sensor],
       r.FileName                                        AS [File],
       r.SourceType                                      AS [Source],
       c.FirstReading                                    AS [First reading],
       c.LastReading                                     AS [Last reading],
       r.ReadingsInFile                                  AS [Readings in file],
       r.SkippedReadings                                 AS [Removed (time gaps)],
       c.Analysed                                        AS [Analysed],
       c.Extreme                                         AS [Extreme],
       c.ExtremeHigh                                     AS [High],
       c.ExtremeLow                                      AS [Low],
       c.Persistent                                      AS [Persistent],
       c.ConfirmedShift                                  AS [Confirmed shift],
       c.MaterialChange                                  AS [Material change],
       CAST(100.0 * c.Extreme / NULLIF(c.Analysed, 0) AS DECIMAL(6,2)) AS [Extreme %],
       CAST(c.MinValue AS DECIMAL(12,2))                 AS [Min],
       CAST(c.AvgValue AS DECIMAL(12,2))                 AS [Average],
       CAST(c.MaxValue AS DECIMAL(12,2))                 AS [Max],
       r.UnitSymbol                                      AS [Units],
       g.Gaps                                            AS [Time gaps],
       CAST(g.GapHours AS DECIMAL(10,1))                 AS [Gap hours],
       r.BaselineMethod                                  AS [Baseline],
       r.WindowSize                                      AS [Window],
       r.K_E                                             AS [k],
       rf.ResultFiles                                    AS [Result files],
       rp.Reports                                        AS [Reports],
       r.Status                                          AS [Status],
       r.AppBuild                                        AS [Build]
FROM #runs AS r
LEFT JOIN #counts AS c ON c.AnalysisRunId = r.AnalysisRunId
OUTER APPLY (SELECT COUNT(*) AS Gaps, SUM(t.GapHours) AS GapHours
             FROM ta.TimeGap t WHERE t.AnalysisRunId = r.AnalysisRunId) AS g
OUTER APPLY (SELECT COUNT(*) AS ResultFiles FROM ta.ResultFile f WHERE f.AnalysisRunId = r.AnalysisRunId) AS rf
OUTER APPLY (SELECT COUNT(*) AS Reports     FROM ta.Report p     WHERE p.AnalysisRunId = r.AnalysisRunId) AS rp
ORDER BY r.RunAt DESC;

-- 2. by day ------------------------------------------------------------------
SELECT CAST(r.RunAt AS DATE)                             AS [Day],
       COUNT(*)                                          AS [Runs],
       COUNT(DISTINCT r.FileName)                        AS [Files],
       SUM(c.Analysed)                                   AS [Readings analysed],
       SUM(c.Extreme)                                    AS [Extreme],
       SUM(c.Persistent)                                 AS [Persistent],
       SUM(c.ConfirmedShift)                             AS [Confirmed shift],
       SUM(CASE WHEN r.Status = 'Failed' THEN 1 ELSE 0 END) AS [Failed runs]
FROM #runs AS r
LEFT JOIN #counts AS c ON c.AnalysisRunId = r.AnalysisRunId
GROUP BY CAST(r.RunAt AS DATE)
ORDER BY [Day] DESC;

-- 3. by site / sensor --------------------------------------------------------
SELECT r.SiteName                                        AS [Site],
       r.ChannelName                                     AS [Sensor],
       COUNT(*)                                          AS [Runs],
       MIN(c.FirstReading)                               AS [Data from],
       MAX(c.LastReading)                                AS [Data to],
       SUM(c.Analysed)                                   AS [Readings analysed],
       SUM(c.Extreme)                                    AS [Extreme],
       CAST(100.0 * SUM(c.Extreme) / NULLIF(SUM(c.Analysed), 0) AS DECIMAL(6,2)) AS [Extreme %],
       SUM(c.ConfirmedShift)                             AS [Confirmed shift],
       MAX(r.RunAt)                                      AS [Last run]
FROM #runs AS r
LEFT JOIN #counts AS c ON c.AnalysisRunId = r.AnalysisRunId
GROUP BY r.SiteName, r.ChannelName
ORDER BY r.SiteName, r.ChannelName;

-- 4. reports generated in the period -----------------------------------------
SELECT p.ReportId                                        AS [Report],
       CAST(p.GeneratedAtUtc AT TIME ZONE 'UTC' AT TIME ZONE @TimeZone AS DATETIME2(0)) AS [Generated at],
       p.GeneratedBy                                     AS [By],
       p.AnalysisRunId                                   AS [Run],
       r.SiteName                                        AS [Site],
       r.ChannelName                                     AS [Sensor],
       p.FileName                                        AS [File],
       p.Scope                                           AS [Scope],
       p.PeriodStart                                     AS [Period from],
       p.PeriodEnd                                       AS [Period to],
       p.AISource                                        AS [AI source],
       p.AIModel                                         AS [AI model],
       CAST(p.FileSizeBytes / 1024.0 AS DECIMAL(10,1))   AS [KB]
FROM ta.Report AS p
JOIN #runs AS r ON r.AnalysisRunId = p.AnalysisRunId
ORDER BY p.GeneratedAtUtc DESC;

-- 5. problems: failed runs and files that did not load -----------------------
SELECT 'Run'                                             AS [What],
       r.AnalysisRunId                                   AS [Id],
       r.RunAt                                           AS [When],
       r.FileName                                        AS [File],
       r.Status                                          AS [Status],
       CAST(NULL AS NVARCHAR(4000))                      AS [Message]
FROM #runs AS r
WHERE r.Status <> 'ResultsLoaded'
UNION ALL
SELECT 'Source file', sf.SourceFileId,
       CAST(sf.LoadedAtUtc AT TIME ZONE 'UTC' AT TIME ZONE @TimeZone AS DATETIME2(0)),
       sf.FileName, sf.LoadStatus, LEFT(sf.LoadMessage, 4000)
FROM ta.SourceFile AS sf
WHERE sf.LoadStatus <> 'Loaded'
  AND sf.SourceFileId IN (SELECT ar.SourceFileId FROM ta.AnalysisRun ar WHERE ar.AnalysisRunId IN (SELECT AnalysisRunId FROM #runs))
UNION ALL
SELECT 'Result file', f.ResultFileId,
       CAST(f.SavedAtUtc AT TIME ZONE 'UTC' AT TIME ZONE @TimeZone AS DATETIME2(0)),
       f.FileName, f.LoadStatus, LEFT(f.LoadMessage, 4000)
FROM ta.ResultFile AS f
WHERE f.LoadStatus <> 'Loaded'
  AND f.AnalysisRunId IN (SELECT AnalysisRunId FROM #runs)
ORDER BY [When] DESC;

DROP TABLE #counts;
DROP TABLE #runs;
