-- PostgreSQL. Run the numbered blocks separately in a disposable database.
-- 1. Session A. Stop on any setup error, including an existing table.
BEGIN;
CREATE TABLE public.efvet_lock_probe (id integer PRIMARY KEY, value integer NOT NULL);
INSERT INTO public.efvet_lock_probe VALUES (1, 0);
COMMIT;

-- 2. Session A. The ordinary index build holds SHARE until transaction end.
BEGIN;
CREATE INDEX efvet_probe_idx ON public.efvet_lock_probe (value);
SELECT mode, granted FROM pg_locks
WHERE pid = pg_backend_pid() AND relation = 'public.efvet_lock_probe'::regclass;

-- 3. Session B. Autocommit. The read succeeds. The update should time out (55P03).
SET lock_timeout = '3s';
SELECT * FROM public.efvet_lock_probe;
UPDATE public.efvet_lock_probe SET value = 1 WHERE id = 1;

-- 4. Session A. Undo the build and release the lock.
ROLLBACK;

-- 5. Session B. Retry the same write. Expect one row with value 1.
UPDATE public.efvet_lock_probe SET value = 1 WHERE id = 1 RETURNING *;
RESET lock_timeout;

-- 6. Session A. Clean up only after successful setup and the retry.
DROP TABLE public.efvet_lock_probe;
