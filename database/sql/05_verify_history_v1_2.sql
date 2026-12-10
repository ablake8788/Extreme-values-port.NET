/* ============================================================================
   05_verify_history_v1_2.sql - check the 1.2 columns and see a saved run's
   full report data (what the History tab rebuilds)
   Extreme & Change Analytics Lab (Titanium Analytics), history database PBI_Projects

   READ ONLY - changes nothing. Run the whole file (F5) in SSMS, or select one
   part and press F5. SQL Server 2016 or newer.

   PART 1  SCHEMA      every 1.2 column, index, procedure and view: OK / MISSING
   PART 2  SAVED DATA  sensors with their details, latest runs, outside temperature
                       coverage per run
   PART 3  ONE RUN     (set @RunId below; NULL = the latest run)
     3.1  run, sensor, file, settings, step 2 choices
     3.2  summary: counted from the results vs saved in SummaryJson (must match)
     3.3  readings by state
     3.4  outside temperature (report section 2b): coverage, min / max / mean,
          gap outside - value, correlation, change of value per degree outside
     3.5  gap by Day / Night and by hour of day
     3.6  extremes on the hottest / coolest quarter of outside temperatures
     3.7  by month
     3.8  extreme readings with the outside temperature at that time
     3.9  time gaps removed by Max time gap
     3.10 raw readings of the source file (outside temperature coverage)
     3.11 reports saved for the run
     3.12 every result row (all columns, like the results CSV) - set @AllRows = 1
   ============================================================================ */
USE PBI_Projects;
GO
SET NOCOUNT ON;
GO

/* ============================================================================
   PART 1 - SCHEMA (version 1.2)
   ============================================================================ */
/* 1.1 Columns: 12 rows, all OK */
SELECT x.TableName, x.ColumnName, x.ExpectedType,
       TYPE_NAME(c.user_type_id)
         + CASE WHEN TYPE_NAME(c.user_type_id) IN ('nvarchar','varchar')
                THEN '(' + IIF(c.max_length = -1, 'MAX', CAST(IIF(TYPE_NAME(c.user_type_id) = 'nvarchar', c.max_length / 2, c.max_length) AS varchar(10))) + ')'
                WHEN TYPE_NAME(c.user_type_id) = 'decimal' THEN CONCAT('(', c.precision, ',', c.scale, ')')
                ELSE '' END                                 AS ActualType,
       IIF(c.column_id IS NULL, 'MISSING', 'OK')             AS [Check]
FROM (VALUES
    ('ta.Sensor',          'SensorExternalId',   'nvarchar(64)'),
    ('ta.Sensor',          'SensorCategory',     'nvarchar(100)'),
    ('ta.Sensor',          'SensorLocation',     'nvarchar(300)'),
    ('ta.Sensor',          'NetworkId',          'nvarchar(64)'),
    ('ta.Sensor',          'Customer',           'nvarchar(150)'),
    ('ta.Sensor',          'Address',            'nvarchar(300)'),
    ('ta.AnalysisRun',     'FiltersJson',        'nvarchar(MAX)'),
    ('ta.AnalysisRun',     'OutsideColumn',      'nvarchar(150)'),
    ('stg.RawReading',     'OutsideTempText',    'nvarchar(40)'),
    ('ta.RawReading',      'OutsideTemperature', 'decimal(12,4)'),
    ('stg.AnalysisResult', 'OutsideTemperature', 'nvarchar(40)'),
    ('ta.AnalysisResult',  'OutsideTemperature', 'float')
) AS x (TableName, ColumnName, ExpectedType)
LEFT JOIN sys.columns AS c ON c.object_id = OBJECT_ID(x.TableName) AND c.name = x.ColumnName
ORDER BY x.TableName, x.ColumnName;

/* 1.2 Sensor uniqueness: UX_Sensor_Channel_External present, old UQ_Sensor_Channel gone */
SELECT 'UX_Sensor_Channel_External (Site + Channel + SensorID)' AS [Object],
       IIF(EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('ta.Sensor')
                   AND name = 'UX_Sensor_Channel_External' AND is_unique = 1), 'OK', 'MISSING') AS [Check]
UNION ALL
SELECT 'UQ_Sensor_Channel (old, must be gone)',
       IIF(OBJECT_ID('ta.UQ_Sensor_Channel', 'UQ') IS NULL, 'OK', 'STILL THERE - run 03_upgrade_history_v1_2.sql')
UNION ALL
SELECT 'CK_Run_Filters (FiltersJson is JSON)',
       IIF(OBJECT_ID('ta.CK_Run_Filters', 'C') IS NOT NULL, 'OK', 'MISSING');

/* 1.3 Procedures and views use the new columns (else re-run titanium_analytics_history.sql) */
SELECT x.ObjectName, x.MustMention,
       IIF(m.definition LIKE '%' + x.MustMention + '%', 'OK',
           IIF(m.object_id IS NULL, 'MISSING', 'OLD - re-run titanium_analytics_history.sql')) AS [Check]
FROM (VALUES
    ('ta.usp_LoadRawReadings',         'OutsideTempText'),
    ('ta.usp_LoadAnalysisResults',     'OutsideTemperature'),
    ('ta.vw_RawReading_SourceLayout',  'OutsideTemperature'),
    ('ta.vw_AnalysisResult_CsvLayout', 'OutsideTemperature'),
    ('ta.vw_RunHistory',               'SensorExternalId')
) AS x (ObjectName, MustMention)
LEFT JOIN sys.sql_modules AS m ON m.object_id = OBJECT_ID(x.ObjectName);
GO

/* ============================================================================
   PART 2 - SAVED DATA
   ============================================================================ */
/* 2.1 Sensors with their details (new runs fill SensorID, Customer, ...) */
SELECT se.SensorId, si.SiteName, se.ChannelName, se.SensorExternalId AS SensorID, se.SensorCategory,
       se.SensorLocation, se.NetworkId, se.Customer, se.Address, se.UnitSymbol,
       (SELECT COUNT(*) FROM ta.AnalysisRun ar WHERE ar.SensorId = se.SensorId) AS Runs
FROM ta.Sensor AS se JOIN ta.Site AS si ON si.SiteId = se.SiteId
ORDER BY si.SiteName, se.ChannelName, se.SensorExternalId;

/* 2.2 Latest 20 runs: outside temperature saved? (WithOutside = Results for files that have it) */
SELECT TOP (20) h.AnalysisRunId, h.RunAtUtc, h.RunBy, h.SiteName, h.ChannelName, h.SensorID, h.SourceFileName,
       h.OutsideColumn, h.Status, h.ResultRowCount, h.ExtremeReadings,
       x.WithOutside,
       CAST(100.0 * x.WithOutside / NULLIF(x.Results, 0) AS decimal(5,1)) AS OutsideCoveragePct,
       CASE WHEN h.OutsideColumn IS NULL THEN 'no outside temperature in file (or saved before 1.2)'
            WHEN x.WithOutside = 0 THEN 'PROBLEM - column known but no values: re-run titanium_analytics_history.sql'
            ELSE 'OK' END AS [Check],
       h.Reports
FROM ta.vw_RunHistory AS h
CROSS APPLY (SELECT COUNT(*) AS Results, COUNT(r.OutsideTemperature) AS WithOutside
             FROM ta.AnalysisResult AS r WHERE r.AnalysisRunId = h.AnalysisRunId) AS x
ORDER BY h.AnalysisRunId DESC;
GO

/* ============================================================================
   PART 3 - ONE RUN: the full report data
   ============================================================================ */
DECLARE @RunId   INT = NULL;     -- e.g. 12 ; NULL = the latest run
DECLARE @AllRows BIT = 0;        -- 1 = also list every result row (3.12)

IF @RunId IS NULL SELECT @RunId = MAX(AnalysisRunId) FROM ta.AnalysisRun;
IF @RunId IS NULL OR NOT EXISTS (SELECT 1 FROM ta.AnalysisRun WHERE AnalysisRunId = @RunId)
BEGIN
    RAISERROR('No saved run with that number - see the list in 2.2.', 16, 1);
    RETURN;
END
PRINT CONCAT('Run #', @RunId);

/* 3.1 Run, sensor, file, settings, step 2 choices */
SELECT ar.AnalysisRunId, ar.RunAtUtc, ar.RunBy, ar.Status, si.SiteName, se.ChannelName,
       se.SensorExternalId AS SensorID, se.SensorCategory, se.SensorLocation, se.Customer, se.Address,
       sf.FileName, sf.SourceType, ar.SheetName, ar.ValueColumn, ar.OutsideColumn, ar.FiltersJson,
       ar.DateFrom, ar.DateTo, ar.BaselineMethod, ar.WindowSize, ar.K_E, ar.K_P, ar.N_P, ar.N_M, ar.K_M, ar.N_Exit,
       ar.EwmaAlpha, ar.PercentileP, ar.K_IQR, ar.RocWindow, ar.RocBaselineWindow, ar.RocK,
       ar.FrequencyWindow, ar.FrequencyMinCount, ar.W_Magnitude, ar.W_Duration, ar.W_Frequency,
       ar.MaxGapMinutes, ar.SkippedReadings, ar.ReadingsInFile, ar.ResultRowCount, ar.AppBuild, ar.AppVersion
FROM ta.AnalysisRun AS ar
JOIN ta.Sensor AS se ON se.SensorId = ar.SensorId
JOIN ta.Site AS si ON si.SiteId = se.SiteId
JOIN ta.SourceFile AS sf ON sf.SourceFileId = ar.SourceFileId
WHERE ar.AnalysisRunId = @RunId;

/* 3.2 Summary: counted from the saved results vs the run's SummaryJson (Check must be OK) */
DECLARE @sj NVARCHAR(MAX) = (SELECT SummaryJson FROM ta.AnalysisRun WHERE AnalysisRunId = @RunId);
WITH c AS (
    SELECT COUNT(*)                                                    AS row_count,
           SUM(CAST(ExtremeFlag AS int))                               AS extreme_periods,
           SUM(IIF([State] = 'Persistent', 1, 0))                      AS persistent_periods,
           SUM(IIF([State] = 'Confirmed/Materialized Shift', 1, 0))    AS confirmed_shift_periods,
           SUM(CAST(MaterialExtremeFlag AS int))                       AS material_extreme_periods,
           SUM(CAST(AbnormalChangeFlag AS int))                        AS abnormal_change_periods,
           SUM(CAST(MaterialChangeFlag AS int))                        AS material_change_periods,
           MAX(ABS(ZScore))                                            AS max_abs_zscore
    FROM ta.AnalysisResult WHERE AnalysisRunId = @RunId
)
SELECT v.Metric, v.Counted, v.Saved,
       CASE WHEN v.Saved IS NULL OR v.Counted IS NULL THEN '-'
            WHEN ABS(v.Counted - v.Saved) < 0.0001 THEN 'OK' ELSE 'DIFFERENT' END AS [Check]
FROM c
CROSS APPLY (VALUES
    ('Readings analysed (row_count)',  CAST(c.row_count AS float),               TRY_CONVERT(float, JSON_VALUE(@sj, '$.row_count'))),
    ('Extreme',                        CAST(c.extreme_periods AS float),         TRY_CONVERT(float, JSON_VALUE(@sj, '$.extreme_periods'))),
    ('Persistent',                     CAST(c.persistent_periods AS float),      TRY_CONVERT(float, JSON_VALUE(@sj, '$.persistent_periods'))),
    ('Confirmed shift',                CAST(c.confirmed_shift_periods AS float), TRY_CONVERT(float, JSON_VALUE(@sj, '$.confirmed_shift_periods'))),
    ('Material extreme',               CAST(c.material_extreme_periods AS float),TRY_CONVERT(float, JSON_VALUE(@sj, '$.material_extreme_periods'))),
    ('Abnormal change',                CAST(c.abnormal_change_periods AS float), TRY_CONVERT(float, JSON_VALUE(@sj, '$.abnormal_change_periods'))),
    ('Material change',                CAST(c.material_change_periods AS float), TRY_CONVERT(float, JSON_VALUE(@sj, '$.material_change_periods'))),
    ('Peak |Z|',                       c.max_abs_zscore,                         TRY_CONVERT(float, JSON_VALUE(@sj, '$.max_abs_zscore'))),
    ('Skipped readings (Max time gap)', NULL,                                    TRY_CONVERT(float, JSON_VALUE(@sj, '$.skipped_readings'))),
    ('Readings in file',               NULL,                                     TRY_CONVERT(float, JSON_VALUE(@sj, '$.readings_in_file')))
) AS v (Metric, Counted, Saved);

/* 3.3 Readings by state */
SELECT [State], COUNT(*) AS Readings,
       CAST(100.0 * COUNT(*) / SUM(COUNT(*)) OVER () AS decimal(5,2)) AS Pct,
       MIN(ReadingTime) AS FirstTime, MAX(ReadingTime) AS LastTime
FROM ta.AnalysisResult WHERE AnalysisRunId = @RunId
GROUP BY [State] ORDER BY Readings DESC;

/* 3.4 Outside temperature - report section 2b */
WITH b AS (
    SELECT CAST(Value AS float) AS v, OutsideTemperature AS o FROM ta.AnalysisResult
    WHERE AnalysisRunId = @RunId AND OutsideTemperature IS NOT NULL
), s AS (
    SELECT CAST(COUNT(*) AS float) AS n, SUM(v) AS sv, SUM(o) AS so, SUM(v * v) AS svv, SUM(o * o) AS soo,
           SUM(v * o) AS svo, MIN(o) AS omin, MAX(o) AS omax, AVG(o) AS omean, AVG(v) AS vmean,
           AVG(o - v) AS gap_mean, MIN(o - v) AS gap_min, MAX(o - v) AS gap_max
    FROM b
), k AS (
    SELECT s.*, s.n * s.svv - s.sv * s.sv AS vv, s.n * s.soo - s.so * s.so AS oo, s.n * s.svo - s.sv * s.so AS vo
    FROM s
), r AS (
    SELECT k.*, CASE WHEN k.vv > 0 AND k.oo > 0 AND k.n >= 24 THEN k.vo / SQRT(k.vv * k.oo) END AS corr
    FROM k
)
SELECT (SELECT OutsideColumn FROM ta.AnalysisRun WHERE AnalysisRunId = @RunId) AS OutsideColumn,
       CAST(r.n AS int) AS ReadingsWithOutside,
       (SELECT COUNT(*) FROM ta.AnalysisResult WHERE AnalysisRunId = @RunId) AS ReadingsTotal,
       CAST(100.0 * r.n / NULLIF((SELECT COUNT(*) FROM ta.AnalysisResult WHERE AnalysisRunId = @RunId), 0) AS decimal(5,1)) AS CoveragePct,
       ROUND(r.omin, 2) AS OutsideMin, ROUND(r.omax, 2) AS OutsideMax, ROUND(r.omean, 2) AS OutsideMean,
       ROUND(r.vmean, 2) AS ValueMeanSameReadings,
       ROUND(r.gap_mean, 2) AS GapMean_OutsideMinusValue, ROUND(r.gap_min, 2) AS GapMin, ROUND(r.gap_max, 2) AS GapMax,
       ROUND(r.corr, 2) AS Correlation,
       CASE WHEN r.corr IS NULL THEN NULL
            WHEN ABS(r.corr) < 0.2 THEN 'none or very weak' WHEN ABS(r.corr) < 0.4 THEN 'weak'
            WHEN ABS(r.corr) < 0.7 THEN 'moderate' ELSE 'strong' END
         + CASE WHEN r.corr < 0 THEN ' (moves against outside)' WHEN r.corr > 0 THEN ' (follows outside)' ELSE '' END AS Relationship,
       CASE WHEN r.oo > 0 AND r.n >= 48 THEN ROUND(r.vo / r.oo, 3) END AS ValueChangePerDegreeOutside
FROM r;

/* 3.5 Gap (outside - value) by Day / Night and by hour of day */
SELECT ISNULL(DayNight, '(not in file)') AS DayNight, COUNT(*) AS Readings,
       ROUND(AVG(OutsideTemperature), 2) AS OutsideMean, ROUND(AVG(CAST(Value AS float)), 2) AS ValueMean,
       ROUND(AVG(OutsideTemperature - CAST(Value AS float)), 2) AS GapMean,
       SUM(CAST(ExtremeFlag AS int)) AS Extreme
FROM ta.AnalysisResult WHERE AnalysisRunId = @RunId AND OutsideTemperature IS NOT NULL
GROUP BY DayNight ORDER BY DayNight;

SELECT DATEPART(HOUR, ReadingTime) AS HourOfDay, COUNT(*) AS Readings,
       ROUND(AVG(OutsideTemperature), 2) AS OutsideTypical, ROUND(AVG(CAST(Value AS float)), 2) AS ValueTypical,
       ROUND(AVG(OutsideTemperature - CAST(Value AS float)), 2) AS GapMean,
       SUM(CAST(ExtremeFlag AS int)) AS Extreme
FROM ta.AnalysisResult WHERE AnalysisRunId = @RunId AND OutsideTemperature IS NOT NULL
GROUP BY DATEPART(HOUR, ReadingTime) ORDER BY HourOfDay;

/* 3.6 Extremes on the hottest / coolest quarter of outside temperatures */
WITH q AS (
    SELECT ExtremeFlag, OutsideTemperature, NTILE(4) OVER (ORDER BY OutsideTemperature) AS Quarter
    FROM ta.AnalysisResult WHERE AnalysisRunId = @RunId AND OutsideTemperature IS NOT NULL
)
SELECT Quarter,
       CASE Quarter WHEN 1 THEN 'coolest quarter' WHEN 4 THEN 'hottest quarter' ELSE 'middle' END AS OutsideBand,
       ROUND(MIN(OutsideTemperature), 2) AS OutsideFrom, ROUND(MAX(OutsideTemperature), 2) AS OutsideTo,
       COUNT(*) AS Readings, SUM(CAST(ExtremeFlag AS int)) AS Extreme,
       CAST(100.0 * SUM(CAST(ExtremeFlag AS int)) / COUNT(*) AS decimal(5,2)) AS ExtremePct
FROM q GROUP BY Quarter ORDER BY Quarter;

/* 3.7 By month */
SELECT YEAR(ReadingTime) AS [Year], MONTH(ReadingTime) AS [Month], COUNT(*) AS Readings,
       ROUND(AVG(CAST(Value AS float)), 2) AS ValueMean, ROUND(MIN(CAST(Value AS float)), 2) AS ValueMin,
       ROUND(MAX(CAST(Value AS float)), 2) AS ValueMax,
       SUM(CAST(ExtremeFlag AS int)) AS Extreme, SUM(IIF([State] = 'Persistent', 1, 0)) AS Persistent,
       SUM(CAST(AbnormalChangeFlag AS int)) AS AbnormalChange,
       ROUND(AVG(OutsideTemperature), 2) AS OutsideMean,
       ROUND(AVG(OutsideTemperature - CAST(Value AS float)), 2) AS GapMean
FROM ta.AnalysisResult WHERE AnalysisRunId = @RunId
GROUP BY YEAR(ReadingTime), MONTH(ReadingTime) ORDER BY [Year], [Month];

/* 3.8 Extreme readings with the outside temperature at that time (largest |Z| first, top 200) */
SELECT TOP (200) RowNumber, ReadingTime, Value, [State], ExtremeDirection, ROUND(ZScore, 2) AS ZScore,
       ROUND(LowerLimit, 2) AS LowerLimit, ROUND(UpperLimit, 2) AS UpperLimit, DayNight,
       OutsideTemperature, ROUND(OutsideTemperature - CAST(Value AS float), 2) AS Gap,
       EventStartTime, EventEndTime, PersistenceCount, ROUND(MaterialityScore, 3) AS MaterialityScore
FROM ta.AnalysisResult
WHERE AnalysisRunId = @RunId AND ExtremeFlag = 1
ORDER BY ABS(ZScore) DESC, ReadingTime;

/* 3.9 Time gaps removed by Max time gap */
SELECT GapNumber, BeforeTime, BeforeValue, AfterTime, AfterValue, GapMinutes, GapHours,
       EstMissingReadings, IntervalMinutes, MeasuredOn, BeforeSourceRow, AfterSourceRow
FROM ta.TimeGap WHERE AnalysisRunId = @RunId ORDER BY GapNumber;

/* 3.10 Raw readings of the source file (the file is loaded once per sensor) */
SELECT rr.SourceFileId, COUNT(*) AS RawReadings, COUNT(rr.OutsideTemperature) AS WithOutside,
       MIN(rr.LocalTimestamp) AS FirstReading, MAX(rr.LocalTimestamp) AS LastReading,
       ROUND(MIN(rr.OutsideTemperature), 2) AS OutsideMin, ROUND(MAX(rr.OutsideTemperature), 2) AS OutsideMax
FROM ta.RawReading AS rr
WHERE rr.SourceFileId = (SELECT SourceFileId FROM ta.AnalysisRun WHERE AnalysisRunId = @RunId)
  AND rr.SensorId     = (SELECT SensorId FROM ta.AnalysisRun WHERE AnalysisRunId = @RunId)
GROUP BY rr.SourceFileId;

/* 3.11 Reports saved for the run */
SELECT ReportId, FileName, LocationLabel, UnitsLabel, Scope, PeriodStart, PeriodEnd, AISource, AIModel,
       FileSizeBytes, GeneratedAtUtc, GeneratedBy,
       IIF(FactsJson LIKE '%outside_temperature%', 'yes', 'no') AS FactsHaveOutside
FROM ta.Report WHERE AnalysisRunId = @RunId ORDER BY ReportId;

/* 3.12 Every result row, columns as in the results CSV (only with @AllRows = 1) */
IF @AllRows = 1
    SELECT v.*
    FROM ta.vw_AnalysisResult_CsvLayout AS v
    WHERE v.AnalysisRunId = @RunId
    ORDER BY v.RowNumber;
GO
