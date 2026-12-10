/* ============================================================================
   extreme_data_export.sql - recreate an "extreme_data_..._pN.xlsx" export
   Extreme & Change Analytics Lab (Titanium Analytics), history database PBI_Projects

   The chart's "Data (Excel)" button saves the readings of one chart page as
   extreme_data_<series>_<YYYYMMDD-HHMM>_to_<YYYYMMDD-HHMM>_p<N>.xlsx
   in the browser; the file itself is not stored. Once the analysis was saved
   with "Save to history", the same rows are in ta.AnalysisResult. This query
   returns them with the file's 31 columns, in the same order and format
   (Timestamp yyyy-mm-dd hh:mm:ss, flags TRUE / FALSE, empty = NULL).

   Set the three values below:
     @RunId  the saved run ("Saved to the history database as run #N";
             list: SELECT * FROM ta.vw_RunHistory ORDER BY AnalysisRunId DESC;)
     @From   first time in the file name   20250201-1648 -> '2025-02-01 16:48:00'
     @To     last time in the file name + 1 minute
                                            20250211-2159 -> '2025-02-11 22:00:00'
   Then F5. Save Results As... CSV (or Copy with Headers into Excel) gives the
   same table as the file; NULLs become empty cells. Read only - changes nothing.
   ============================================================================ */
USE PBI_Projects;

DECLARE @RunId INT       = 2;                       -- the saved run
DECLARE @From  DATETIME2 = '2025-02-01 16:48:00';   -- first reading of the file
DECLARE @To    DATETIME2 = '2025-02-11 22:00:00';   -- just after the last reading (21:59)

-- the run these rows belong to
SELECT AnalysisRunId, RunAtUtc, SiteName, ChannelName, SourceFileName, DateFrom, DateTo,
       BaselineMethod, WindowSize, K_E, MaxGapMinutes, ResultRowCount, Status
FROM ta.vw_RunHistory
WHERE AnalysisRunId = @RunId;

-- the export
SELECT
    CONVERT(varchar(19), ReadingTime, 120)                            AS [Timestamp],
    Value,
    MovingAverage,
    RollingStdDev,
    UpperLimit,
    LowerLimit,
    ZScore,
    CASE WHEN ExtremeFlag = 1         THEN 'TRUE' ELSE 'FALSE' END    AS ExtremeFlag,
    ExtremeDirection,
    [State],
    PersistenceCount,
    ROC,
    ROC_ZScore,
    CASE WHEN AbnormalChangeFlag = 1  THEN 'TRUE' ELSE 'FALSE' END    AS AbnormalChangeFlag,
    CASE WHEN MaterialChangeFlag = 1  THEN 'TRUE' ELSE 'FALSE' END    AS MaterialChangeFlag,
    MaterialityScore,
    CASE WHEN ConfirmedShiftFlag = 1  THEN 'TRUE' ELSE 'FALSE' END    AS ConfirmedShiftFlag,
    DeltaLower,
    DeltaLower_pct,
    DeltaUpper,
    DeltaUpper_pct,
    DeltaX,
    CONVERT(varchar(19), EventEndTime, 120)                           AS EventEndTime,
    CONVERT(varchar(19), EventStartTime, 120)                         AS EventStartTime,
    FrequencyCount,
    CASE WHEN MaterialExtremeFlag = 1 THEN 'TRUE' ELSE 'FALSE' END    AS MaterialExtremeFlag,
    MeanZ_event,
    ROC_MeanBaseline,
    ROC_StdDev,
    TimeGap_min,
    DayNight                                                          AS [Day/Night]
FROM ta.AnalysisResult
WHERE AnalysisRunId = @RunId
  AND ReadingTime >= @From
  AND ReadingTime <  @To
ORDER BY ReadingTime;

-- row count (compare with "Readings" on the file's About sheet)
SELECT COUNT(*) AS Readings, MIN(ReadingTime) AS [From], MAX(ReadingTime) AS [To]
FROM ta.AnalysisResult
WHERE AnalysisRunId = @RunId AND ReadingTime >= @From AND ReadingTime < @To;
