-- Plan 3.1: least privilege of the application account (the gMSA of the application pool).
-- Run by a SQL administrator after the FIRST migrations AND after every migration bundle (it is idempotent; a migration can
-- add an INSERT-only table, and the readiness check "audit" fails until the script has denied it):
--   sqlcmd -S <server> -d ged_banque -E -v AppLogin="BANQUE\gged_app$" -i scripts/sql-least-privilege.sql
-- The account may read and write the data, but may NEVER modify or delete the audit trails: they are INSERT-only.
-- The application never needs more (migrations are applied by the deployment bundle under a privileged account).
-- The login itself (CREATE LOGIN [BANQUE\gged_app$] FROM WINDOWS) is created by the DBA beforehand.

IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'$(AppLogin)')
    CREATE USER [$(AppLogin)] FOR LOGIN [$(AppLogin)];

ALTER ROLE db_datareader ADD MEMBER [$(AppLogin)];
ALTER ROLE db_datawriter ADD MEMBER [$(AppLogin)];

DENY UPDATE, DELETE ON OBJECT::dbo.AuditLogs TO [$(AppLogin)];
DENY UPDATE, DELETE ON OBJECT::dbo.AnomaliesLog TO [$(AppLogin)];
