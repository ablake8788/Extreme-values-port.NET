/* ============================================================================
   02_upgrade_history_v1_1.sql
   Upgrades the report history tables in PBI_Projects from version 1.0 to 1.1
   (new columns + table ta.TimeGap). Each step is its own batch and PRINTs what
   it did, so the Messages tab shows exactly where something fails.
   Safe to run again. Then run database\tables\titanium_analytics_history.sql
   once more to refresh the procedures and views.
   ============================================================================ */
USE PBI_Projects;
GO
PRINT CONCAT('Database: ', DB_NAME(), '   login: ', SUSER_SNAME());
GO

IF COL_LENGTH(N'ta.SourceFile', N'SourceType') IS NULL
BEGIN
    ALTER TABLE ta.SourceFile ADD SourceType VARCHAR(10) NOT NULL CONSTRAINT DF_SourceFile_Type DEFAULT 'Upload';
    PRINT 'Added ta.SourceFile.SourceType';
END
ELSE PRINT 'ta.SourceFile.SourceType already there';
GO
IF OBJECT_ID(N'ta.CK_SourceFile_Type', N'C') IS NULL
BEGIN
    ALTER TABLE ta.SourceFile ADD CONSTRAINT CK_SourceFile_Type CHECK (SourceType IN ('Upload', 'Live'));
    PRINT 'Added check CK_SourceFile_Type';
END
GO
IF COL_LENGTH(N'ta.SourceFile', N'SourceRef') IS NULL
BEGIN
    ALTER TABLE ta.SourceFile ADD SourceRef NVARCHAR(MAX) NULL;
    PRINT 'Added ta.SourceFile.SourceRef';
END
ELSE PRINT 'ta.SourceFile.SourceRef already there';
GO
IF OBJECT_ID(N'ta.CK_SourceFile_Ref', N'C') IS NULL
BEGIN
    ALTER TABLE ta.SourceFile ADD CONSTRAINT CK_SourceFile_Ref CHECK (SourceRef IS NULL OR ISJSON(SourceRef) = 1);
    PRINT 'Added check CK_SourceFile_Ref';
END
GO
IF OBJECT_ID(N'ta.UQ_SourceFile_Sha', N'UQ') IS NOT NULL
BEGIN
    ALTER TABLE ta.SourceFile DROP CONSTRAINT UQ_SourceFile_Sha;
    PRINT 'Dropped UQ_SourceFile_Sha (one file per sensor now)';
END
GO
IF OBJECT_ID(N'ta.UQ_SourceFile_Sha_Sensor', N'UQ') IS NULL
BEGIN
    ALTER TABLE ta.SourceFile ADD CONSTRAINT UQ_SourceFile_Sha_Sensor UNIQUE (FileSha256, SensorId);
    PRINT 'Added UQ_SourceFile_Sha_Sensor';
END
GO
IF COL_LENGTH(N'ta.AnalysisRun', N'MaxGapMinutes') IS NULL
BEGIN ALTER TABLE ta.AnalysisRun ADD MaxGapMinutes DECIMAL(9,2) NULL; PRINT 'Added ta.AnalysisRun.MaxGapMinutes'; END
GO
IF COL_LENGTH(N'ta.AnalysisRun', N'SkippedReadings') IS NULL
BEGIN ALTER TABLE ta.AnalysisRun ADD SkippedReadings INT NULL; PRINT 'Added ta.AnalysisRun.SkippedReadings'; END
GO
IF COL_LENGTH(N'ta.AnalysisRun', N'ReadingsInFile') IS NULL
BEGIN ALTER TABLE ta.AnalysisRun ADD ReadingsInFile INT NULL; PRINT 'Added ta.AnalysisRun.ReadingsInFile'; END
GO
IF COL_LENGTH(N'stg.AnalysisResult', N'TimeGap_min') IS NULL
BEGIN ALTER TABLE stg.AnalysisResult ADD TimeGap_min NVARCHAR(40) NULL; PRINT 'Added stg.AnalysisResult.TimeGap_min'; END
GO
IF COL_LENGTH(N'ta.AnalysisResult', N'TimeGap_min') IS NULL
BEGIN ALTER TABLE ta.AnalysisResult ADD TimeGap_min FLOAT NULL; PRINT 'Added ta.AnalysisResult.TimeGap_min'; END
GO
IF OBJECT_ID(N'ta.TimeGap', N'U') IS NULL
BEGIN
    CREATE TABLE ta.TimeGap (
        AnalysisRunId        INT            NOT NULL CONSTRAINT FK_TimeGap_Run REFERENCES ta.AnalysisRun (AnalysisRunId),
        GapNumber            INT            NOT NULL,
        BeforeTime           DATETIME2(0)   NULL,
        BeforeValue          FLOAT          NULL,
        BeforeSourceRow      INT            NULL,
        AfterTime            DATETIME2(0)   NOT NULL,
        AfterValue           FLOAT          NULL,
        AfterSourceRow       INT            NULL,
        GapMinutes           FLOAT          NOT NULL,
        GapHours             FLOAT          NULL,
        EstMissingReadings   INT            NULL,
        IntervalMinutes      INT            NULL,
        MeasuredOn           VARCHAR(12)    NULL,
        ContextJson          NVARCHAR(MAX)  NULL,
        CONSTRAINT PK_TimeGap PRIMARY KEY CLUSTERED (AnalysisRunId, GapNumber),
        CONSTRAINT CK_TimeGap_Context CHECK (ContextJson IS NULL OR ISJSON(ContextJson) = 1)
    );
    PRINT 'Created ta.TimeGap';
END
ELSE PRINT 'ta.TimeGap already there';
GO

/* Check: three numbers, no NULL */
SELECT DB_NAME()                                      AS [database],
       COL_LENGTH('ta.SourceFile', 'SourceType')     AS SourceType,
       COL_LENGTH('ta.AnalysisRun', 'MaxGapMinutes') AS MaxGapMinutes,
       OBJECT_ID('ta.TimeGap')                       AS TimeGapTable;
GO
