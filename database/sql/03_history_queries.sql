/* ============================================================================
   03_history_queries.sql - look at the saved analysis history (PBI_Projects)
   Run the whole file (F5), or select one query and press F5.
   @RunId = the run to look at; NULL = the latest run.
   ============================================================================ */
USE PBI_Projects;
GO

DECLARE @RunId INT = NULL;          -- e.g. 3 ; NULL = latest
IF @RunId IS NULL SELECT @RunId = MAX(AnalysisRunId) FROM ta.AnalysisRun;

/* 1. All runs, newest first */
SELECT AnalysisRunId, RunAtUtc, RunBy, SiteName, ChannelName, SourceType, SourceFileName,
       DateFrom, DateTo, BaselineMethod, WindowSize, K_E, MaxGapMinutes, SkippedReadings,
       ResultRowCount, ExtremeReadings, ResultFiles, Reports, LatestReport, Status
FROM ta.vw_RunHistory
ORDER BY AnalysisRunId DESC;

/* 2. The chosen run: all parameters */
SELECT r.AnalysisRunId, r.RunAtUtc, r.RunBy, r.Status, f.FileName, r.SheetName,
       r.TimestampColumn, r.ValueColumn, r.DateFrom, r.DateTo,
       r.BaselineMethod, r.WindowSize, r.EwmaAlpha, r.K_E, r.K_P, r.N_P, r.N_M, r.K_M, r.N_Exit,
       r.PercentileP, r.K_IQR, r.RocWindow, r.RocBaselineWindow, r.RocK,
       r.FrequencyWindow, r.FrequencyMinCount, r.W_Magnitude, r.W_Duration, r.W_Frequency,
       r.MaxGapMinutes, r.SkippedReadings, r.ReadingsInFile, r.ResultRowCount,
       r.AppBuild, r.AppVersion, r.GitCommit, r.ParametersJson, r.SummaryJson
FROM ta.AnalysisRun r
JOIN ta.SourceFile f ON f.SourceFileId = r.SourceFileId
WHERE r.AnalysisRunId = @RunId;

/* 3. The chosen run: readings per state */
SELECT [State], COUNT(*) AS Readings,
       SUM(CAST(ExtremeFlag AS INT)) AS Extreme, SUM(CAST(AbnormalChangeFlag AS INT)) AS AbnormalChange,
       SUM(CAST(MaterialChangeFlag AS INT)) AS MaterialChange,
       MIN(ReadingTime) AS FirstReading, MAX(ReadingTime) AS LastReading
FROM ta.AnalysisResult
WHERE AnalysisRunId = @RunId
GROUP BY [State]
ORDER BY Readings DESC;

/* 4. The chosen run: readings that are not Normal */
SELECT RowNumber, ReadingTime, Value, DayNight, [State], ExtremeDirection, ZScore,
       UpperLimit, LowerLimit, PersistenceCount, EventStartTime, EventEndTime,
       ROC_ZScore, MaterialityScore, TimeGap_min
FROM ta.AnalysisResult
WHERE AnalysisRunId = @RunId AND [State] <> 'Normal'
ORDER BY ReadingTime;

/* 5. The chosen run: readings removed by Max time gap */
SELECT GapNumber, BeforeTime, BeforeValue, BeforeSourceRow, AfterTime, AfterValue, AfterSourceRow,
       GapMinutes, GapHours, EstMissingReadings, IntervalMinutes, MeasuredOn
FROM ta.TimeGap
WHERE AnalysisRunId = @RunId
ORDER BY GapNumber;

/* 6. The chosen run: reports */
SELECT ReportId, FileName, Scope, LocationLabel, UnitsLabel, PeriodStart, PeriodEnd,
       AISource, AIModel, AINote, RemovedSentences, FileSizeBytes, GeneratedAtUtc, GeneratedBy
FROM ta.Report
WHERE AnalysisRunId = @RunId
ORDER BY GeneratedAtUtc;

/* 7. Source files and how they loaded */
SELECT f.SourceFileId, f.FileName, f.SourceType, f.SheetName, f.FileSizeBytes, f.ReadingCount,
       f.FirstReadingUtc, f.LastReadingUtc, f.LoadStatus, f.LoadMessage, f.LoadedAtUtc, f.LoadedBy,
       se.ChannelName, si.SiteName,
       (SELECT COUNT(*) FROM ta.AnalysisRun r WHERE r.SourceFileId = f.SourceFileId) AS Runs
FROM ta.SourceFile f
JOIN ta.Sensor se ON se.SensorId = f.SensorId
JOIN ta.Site si   ON si.SiteId = se.SiteId
ORDER BY f.SourceFileId DESC;

/* 8. Compare runs side by side (same file, different settings) */
SELECT r.AnalysisRunId, r.RunAtUtc, f.FileName, r.DateFrom, r.DateTo, r.BaselineMethod, r.WindowSize,
       r.K_E, r.N_P, r.MaxGapMinutes, r.ResultRowCount,
       SUM(CASE WHEN a.ExtremeFlag = 1 THEN 1 ELSE 0 END)                           AS Extreme,
       SUM(CASE WHEN a.[State] = 'Persistent' THEN 1 ELSE 0 END)                    AS Persistent,
       SUM(CASE WHEN a.[State] = 'Confirmed/Materialized Shift' THEN 1 ELSE 0 END)  AS ConfirmedShift,
       SUM(CASE WHEN a.MaterialChangeFlag = 1 THEN 1 ELSE 0 END)                    AS MaterialChange
FROM ta.AnalysisRun r
JOIN ta.SourceFile f ON f.SourceFileId = r.SourceFileId
LEFT JOIN ta.AnalysisResult a ON a.AnalysisRunId = r.AnalysisRunId
GROUP BY r.AnalysisRunId, r.RunAtUtc, f.FileName, r.DateFrom, r.DateTo, r.BaselineMethod, r.WindowSize,
         r.K_E, r.N_P, r.MaxGapMinutes, r.ResultRowCount
ORDER BY r.AnalysisRunId DESC;
GO

/* 9. Results of a run in the app's results-file layout (export to Excel from the grid)
SELECT * FROM ta.vw_AnalysisResult_CsvLayout WHERE AnalysisRunId = 1 ORDER BY RowNumber;

   10. The original file in its own layout
SELECT * FROM ta.vw_RawReading_SourceLayout WHERE SourceFileId = 1 ORDER BY SourceRowNumber;
*/
