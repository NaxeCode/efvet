import assert from 'node:assert/strict';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const { PGlite } = require(process.env.PGLITE_MODULE || '@electric-sql/pglite');
const db = new PGlite();

async function scalar(sql, params) {
  const { rows } = await db.query(sql, params);
  assert.equal(rows.length, 1, sql);
  return Object.values(rows[0])[0];
}

async function rejected(sql, state) {
  await assert.rejects(db.query(sql), error => {
    console.log(`${sql}: ${error.code} ${error.message}`);
    return error.code === state;
  });
}

async function alter(table, change, rewrite) {
  const sql = `ALTER TABLE ${table} ${change}`;
  const node = () => scalar('SELECT relfilenode FROM pg_class WHERE oid = $1::regclass', [table]);
  const before = await node();
  await db.query(sql);
  const after = await node();
  console.log(`${sql}: relfilenode ${before} -> ${after}`);
  assert.equal(before !== after, rewrite, sql);
}

try {
  console.log(await scalar('SELECT version()'));
  await db.exec(`
    CREATE TABLE ci AS SELECT generate_series(1, 10) AS id;
    CREATE TABLE nn AS TABLE ci;
    CREATE TABLE vd AS TABLE ci;
    CREATE TABLE vc AS SELECT 'x'::varchar(50) AS name FROM ci;
    CREATE TABLE chk (amount integer);
    INSERT INTO chk VALUES (-5), (10);
  `);

  const index = 'CREATE INDEX CONCURRENTLY ci_id_idx ON ci (id)';
  await db.query('BEGIN');
  try {
    await rejected(index, '25001');
  } finally {
    await db.query('ROLLBACK');
  }
  await db.query(index);
  assert.equal(await scalar("SELECT indisvalid FROM pg_index WHERE indexrelid = 'ci_id_idx'::regclass"), true);
  console.log('Concurrent index valid outside the transaction');

  await rejected('ALTER TABLE nn ADD COLUMN status text NOT NULL', '23502');
  await alter('nn', "ADD COLUMN status text NOT NULL DEFAULT 'active'", false);
  assert.equal(await scalar("SELECT count(*)::int FROM nn WHERE status = 'active'"), 10);
  await alter('vd', 'ADD COLUMN uuid_col uuid NOT NULL DEFAULT gen_random_uuid()', true);
  await alter('vd', 'ADD COLUMN score double precision NOT NULL DEFAULT random()', true);
  await alter('vc', 'ALTER COLUMN name TYPE varchar(200)', false);
  await alter('vc', 'ALTER COLUMN name TYPE varchar(20)', true);
  await alter('vc', 'ALTER COLUMN name TYPE text', false);

  const check = 'ALTER TABLE chk ADD CONSTRAINT chk_amount_positive CHECK (amount > 0)';
  await rejected(check, '23514');
  await db.query(`${check} NOT VALID`);
  assert.equal(await scalar("SELECT convalidated FROM pg_constraint WHERE conname = 'chk_amount_positive'"), false);
  assert.equal(await scalar('SELECT count(*)::int FROM chk WHERE amount <= 0'), 1);
  console.log('NOT VALID: convalidated=false, one existing violation');
  await rejected('INSERT INTO chk VALUES (-1)', '23514');
  await rejected('ALTER TABLE chk VALIDATE CONSTRAINT chk_amount_positive', '23514');
} finally {
  await db.close();
}
