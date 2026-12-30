-- SQL Server. Run the numbered blocks separately in a disposable database.
-- 1. Session A. Stop on any setup error, including an existing table.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
CREATE TABLE dbo.efvet_lock_probe (id int PRIMARY KEY, probe_value int NOT NULL);
INSERT INTO dbo.efvet_lock_probe VALUES (1, 0);
COMMIT TRANSACTION;

-- 2. Session A. Leave the schema modification lock in place.
BEGIN TRANSACTION;
ALTER TABLE dbo.efvet_lock_probe ADD probe_flag int NULL;

-- 3. Session B. Autocommit. The read needs a schema stability lock.
-- Expect error 1222 after about three seconds, even with versioned reads.
SET LOCK_TIMEOUT 3000;
SELECT id, probe_value FROM dbo.efvet_lock_probe;

-- 4. Session A. Undo the column addition and release the lock.
ROLLBACK TRANSACTION;

-- 5. Session B. Retry the read. Expect one row with values 1 and 0.
SELECT id, probe_value FROM dbo.efvet_lock_probe;
SET LOCK_TIMEOUT -1;

-- 6. Session A. Clean up only after successful setup and the retry.
DROP TABLE dbo.efvet_lock_probe;
