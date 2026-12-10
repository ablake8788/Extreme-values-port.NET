/* 1. WHO IS BLOCKING WHOM right now (run in a NEW query window) */
SELECT r.session_id                    AS waiting_session,
       r.blocking_session_id           AS blocked_by,
       r.wait_type, r.wait_time / 1000 AS wait_seconds,
       DB_NAME(r.database_id)          AS db,
       s.login_name, s.host_name, s.program_name,
       SUBSTRING(t.text, r.statement_start_offset / 2 + 1,
                 (IIF(r.statement_end_offset = -1, DATALENGTH(t.text), r.statement_end_offset)
                  - r.statement_start_offset) / 2 + 1) AS waiting_statement
FROM sys.dm_exec_requests r
JOIN sys.dm_exec_sessions s ON s.session_id = r.session_id
CROSS APPLY sys.dm_exec_sql_text(r.sql_handle) t
WHERE r.blocking_session_id <> 0
ORDER BY r.wait_time DESC;

/* the HEAD blocker(s): sessions that block others but wait for no one */
SELECT s.session_id AS head_blocker, s.login_name, s.host_name, s.program_name, s.status,
       s.open_transaction_count, s.last_request_end_time,
       (SELECT TOP (1) t.text FROM sys.dm_exec_connections c
        CROSS APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) t
        WHERE c.session_id = s.session_id) AS last_statement
FROM sys.dm_exec_sessions s
WHERE s.session_id IN (SELECT blocking_session_id FROM sys.dm_exec_requests WHERE blocking_session_id <> 0)
  AND s.session_id NOT IN (SELECT session_id FROM sys.dm_exec_requests WHERE blocking_session_id <> 0);

/* 2. OPEN TRANSACTIONS in PBI_Projects (an SSMS window left with BEGIN TRAN, or a stuck save) */
SELECT st.session_id, s.login_name, s.host_name, s.program_name, s.status,
       at.transaction_begin_time,
       DATEDIFF(SECOND, at.transaction_begin_time, SYSDATETIME()) AS open_seconds,
       (SELECT TOP (1) t.text FROM sys.dm_exec_connections c
        CROSS APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) t
        WHERE c.session_id = st.session_id) AS last_statement
FROM sys.dm_tran_session_transactions st
JOIN sys.dm_tran_active_transactions at ON at.transaction_id = st.transaction_id
JOIN sys.dm_exec_sessions s ON s.session_id = st.session_id
WHERE st.is_user_transaction = 1 OR s.database_id = DB_ID('PBI_Projects')
ORDER BY at.transaction_begin_time;

/* 3. REAL DEADLOCKS recorded in the last 24 hours (system_health session) */
WITH x AS (
    SELECT CAST(event_data AS XML) AS e
    FROM sys.fn_xe_file_target_read_file('system_health*.xel', NULL, NULL, NULL)
    WHERE object_name = 'xml_deadlock_report'
)
SELECT e.value('(event/@timestamp)[1]', 'datetime2')                                AS deadlock_utc,
       e.value('(event/data/value/deadlock/victim-list/victimProcess/@id)[1]', 'varchar(50)') AS victim,
       e.query('(event/data/value/deadlock)[1]')                                    AS deadlock_graph
FROM x
WHERE e.value('(event/@timestamp)[1]', 'datetime2') > DATEADD(HOUR, -24, SYSUTCDATETIME())
ORDER BY deadlock_utc DESC;