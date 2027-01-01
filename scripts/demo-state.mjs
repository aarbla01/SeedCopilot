#!/usr/bin/env node
// Demo-only helper: mutates/proves the local demo SQLite store or seed files for the recorded demo.
import { DatabaseSync } from 'node:sqlite';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const dbPath = path.join(repoRoot, 'demo', 'site.db');
const seedRelative = path.join('content-seeds', '2027-01-01-banner-settings.json');
const seedPath = path.join(repoRoot, seedRelative);
const BANNER_KEY = '8f14e45f-ceea-467a-9f9b-2f6f5c9b0a11';
const SITE_SETTINGS_KEY = '55555555-5555-5555-5555-555555555555';

const [command, argument] = process.argv.slice(2);

function withDb(fn) {
  if (!fs.existsSync(dbPath)) throw new Error(`Demo database not found at ${dbPath}. Run the demo seeder first.`);
  const db = new DatabaseSync(dbPath);
  try { db.exec('PRAGMA busy_timeout=3000'); return fn(db); } finally { db.close(); }
}

switch (command) {
  case 'edit-title': {
    const value = argument ?? 'Edited by editor';
    withDb((db) => {
      const row = db.prepare('SELECT Id FROM ContentNodes WHERE Key = ?').get(BANNER_KEY);
      if (!row) throw new Error('Banner settings node not found; apply the banner seed first.');
      db.prepare(`INSERT INTO ContentNodeValues(NodeId, Culture, PropertyAlias, ValueJson) VALUES(?, '', 'title', ?)
                  ON CONFLICT(NodeId, Culture, PropertyAlias) DO UPDATE SET ValueJson = excluded.ValueJson`).run(row.Id, JSON.stringify(value));
    });
    console.log(`Editor change simulated: /site/settings/banner-settings title -> "${value}"`);
    break;
  }
  case 'tamper-seed': {
    const document = JSON.parse(fs.readFileSync(seedPath, 'utf8'));
    const setOnce = document.operations.find((operation) => operation.op === 'setOnce');
    setOnce.values.title = 'Tampered title';
    fs.writeFileSync(seedPath, `${JSON.stringify(document, null, 2)}\n`);
    console.log(`Seed tampered on disk: ${seedRelative.replaceAll('\\', '/')} (title -> "Tampered title")`);
    break;
  }
  case 'restore-seed': {
    execFileSync('git', ['checkout', '--', seedRelative], { cwd: repoRoot });
    console.log(`Restored ${seedRelative.replaceAll('\\', '/')} from git`);
    break;
  }
  case 'proof': {
    withDb((db) => {
      const ledger = db.prepare('SELECT Id, Status, AppliedUtc, Checksum, Reason FROM SeedHistory ORDER BY Id').all();
      console.log('Ledger (SeedHistory):');
      for (const row of ledger) {
        console.log(`  ${row.Id}  ${row.Status}  ${row.AppliedUtc ?? '-'}  checksum ${String(row.Checksum).slice(0, 12)}...  reason="${row.Reason ?? '-'}"`);
      }
      const node = db.prepare('SELECT Id, Published FROM ContentNodes WHERE Key = ?').get(BANNER_KEY);
      if (node) {
        const values = Object.fromEntries(db.prepare("SELECT PropertyAlias, ValueJson FROM ContentNodeValues WHERE NodeId = ? AND Culture = '' ORDER BY PropertyAlias").all(node.Id).map((value) => [value.PropertyAlias, JSON.parse(value.ValueJson)]));
        console.log(`Content: /site/settings/banner-settings published=${node.Published === 1} ${JSON.stringify(values)}`);
      }
      const site = db.prepare('SELECT Id, Published FROM ContentNodes WHERE Key = ?').get(SITE_SETTINGS_KEY);
      if (site) {
        const values = Object.fromEntries(db.prepare("SELECT PropertyAlias, ValueJson FROM ContentNodeValues WHERE NodeId = ? AND Culture = '' ORDER BY PropertyAlias").all(site.Id).map((value) => [value.PropertyAlias, JSON.parse(value.ValueJson)]));
        console.log(`Content: /site/settings/site-settings published=${site.Published === 1} ${JSON.stringify(values)}`);
      }
    });
    break;
  }
  default:
    console.error('Usage: node scripts/demo-state.mjs <edit-title [value] | tamper-seed | restore-seed | proof>');
    process.exit(1);
}
