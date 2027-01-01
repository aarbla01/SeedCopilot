#!/usr/bin/env node
// Demo-only helper: mutates/proves the local demo SQLite store or seed files for the recorded demo.
import { DatabaseSync } from 'node:sqlite';
import { execFileSync, spawn } from 'node:child_process';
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

const toolPath = path.join(repoRoot, 'tools', process.platform === 'win32' ? 'seedcopilot.exe' : 'seedcopilot');

// Drive the installed dotnet tool directly over stdio, exactly as an MCP client does.
// This proves the packaged surface and reads the same ledger/content that OpenCode sees.
function mcpRpc(writeMode, messages, timeoutMs = 20000) {
  return new Promise((resolve, reject) => {
    if (!fs.existsSync(toolPath)) throw new Error(`Packed tool not found at ${toolPath}.`);
    const child = spawn(toolPath, [], {
      cwd: repoRoot,
      env: {
        ...process.env,
        SEEDCOPILOT_DB: dbPath,
        SEEDCOPILOT_SEEDS_DIR: path.join(repoRoot, 'content-seeds'),
        SEEDCOPILOT_WRITE_MODE: writeMode,
        SEEDCOPILOT_ADAPTER: 'sqlite-demo',
      },
      stdio: ['pipe', 'pipe', 'pipe'],
      windowsHide: true,
    });
    const expected = messages.filter((message) => message.id !== undefined).map((message) => message.id);
    const responses = new Map();
    let stdoutBuffer = '';
    let stderrBuffer = '';
    let settled = false;
    const timer = setTimeout(() => finish(new Error(`MCP server timed out. stderr: ${stderrBuffer}`)), timeoutMs);
    function finish(error) {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      try { child.stdin.end(); } catch { /* already closed */ }
      if (error) { child.kill(); reject(error); return; }
      resolve(expected.map((id) => responses.get(id)));
    }
    child.on('error', (error) => finish(new Error(`Could not start MCP server: ${error.message}`)));
    child.stderr.on('data', (chunk) => { stderrBuffer = (stderrBuffer + chunk.toString()).slice(-4000); });
    child.stdout.on('data', (chunk) => {
      stdoutBuffer += chunk.toString();
      let newline;
      while ((newline = stdoutBuffer.indexOf('\n')) >= 0) {
        const line = stdoutBuffer.slice(0, newline).trim();
        stdoutBuffer = stdoutBuffer.slice(newline + 1);
        if (!line) continue;
        let message;
        try { message = JSON.parse(line); } catch { continue; }
        if (message.id !== undefined && expected.includes(message.id)) {
          responses.set(message.id, message);
          if (responses.size === expected.length) finish();
        }
      }
    });
    child.on('exit', (code) => {
      if (!settled) finish(new Error(`MCP server exited (${code}) before replying. stderr: ${stderrBuffer}`));
    });
    for (const message of messages) child.stdin.write(`${JSON.stringify(message)}\n`);
  });
}

async function mcpSession(writeMode, requests) {
  const messages = [
    {
      jsonrpc: '2.0', id: 1, method: 'initialize',
      params: { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'seedcopilot-demo-recorder', version: '1.0.0' } },
    },
    { jsonrpc: '2.0', method: 'notifications/initialized' },
    ...requests.map((request, index) => ({ jsonrpc: '2.0', id: index + 2, ...request })),
  ];
  const responses = await mcpRpc(writeMode, messages);
  for (const response of responses) {
    if (response.error) throw new Error(`MCP error: ${JSON.stringify(response.error)}`);
  }
  // Drop the initialize response: callers only receive the results they requested.
  return responses.slice(1).map((response) => response.result);
}

function textResult(result, label) {
  const text = (result.content ?? []).filter((part) => part.type === 'text').map((part) => part.text).join('\n');
  if (result.isError) throw new Error(`${label} returned isError: ${text}`);
  return text || JSON.stringify(result);
}

async function surfaceProof() {
  const [toolsResult, resourcesResult, promptsResult] = await mcpSession('readonly', [
    { method: 'tools/list', params: {} },
    { method: 'resources/list', params: {} },
    { method: 'prompts/list', params: {} },
  ]);
  const descriptions = new Map((toolsResult.tools ?? []).map((tool) => [tool.name, tool.description ?? '']));
  console.log('Packaged seedcopilot — direct stdio MCP handshake (readonly)');
  console.log(`tools/list: ${toolsResult.tools?.length ?? 0}`);
  for (const name of (toolsResult.tools ?? []).map((tool) => tool.name)) console.log(`  ${name} — ${descriptions.get(name)}`);
  console.log(`resources/list: ${resourcesResult.resources?.length ?? 0}`);
  for (const resource of resourcesResult.resources ?? []) console.log(`  ${resource.uri} — ${resource.name ?? ''}`);
  console.log(`prompts/list: ${promptsResult.prompts?.length ?? 0}`);
  for (const prompt of promptsResult.prompts ?? []) console.log(`  ${prompt.name} — ${prompt.description ?? ''}`);
}

async function historyProof() {
  const [resource] = await mcpSession('readonly', [{ method: 'resources/read', params: { uri: 'seed://history' } }]);
  for (const content of resource.contents ?? []) console.log(content.text ?? '');
}

async function contentProof(contentPath) {
  if (!contentPath) throw new Error('Usage: node scripts/demo-state.mjs content <path>');
  const [tool] = await mcpSession('readonly', [{
    method: 'tools/call',
    params: { name: 'get_content', arguments: { path: contentPath, includeValues: true } },
  }]);
  console.log(textResult(tool, 'get_content'));
}

async function applyProof(reason) {
  const [tool] = await mcpSession('apply', [{
    method: 'tools/call',
    params: { name: 'apply_seeds', arguments: reason ? { reason } : {} },
  }]);
  console.log(textResult(tool, 'apply_seeds'));
}

switch (command) {
  case 'surface': {
    await surfaceProof();
    break;
  }
  case 'history': {
    await historyProof();
    break;
  }
  case 'content': {
    await contentProof(argument);
    break;
  }
  case 'apply': {
    await applyProof(argument);
    break;
  }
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
      const nodeCount = db.prepare('SELECT COUNT(*) AS n FROM ContentNodes').get().n;
      const bannerCount = db.prepare("SELECT COUNT(*) AS n FROM ContentNodes WHERE DocTypeAlias = 'bannerSettings'").get().n;
      const siteCount = db.prepare("SELECT COUNT(*) AS n FROM ContentNodes WHERE DocTypeAlias = 'siteSettings'").get().n;
      console.log(`Totals: ledger rows=${ledger.length} | content nodes=${nodeCount} | bannerSettings=${bannerCount} | siteSettings=${siteCount}`);
    });
    break;
  }
  default:
    console.error('Usage: node scripts/demo-state.mjs <surface | history | content <path> | apply [reason] | edit-title [value] | tamper-seed | restore-seed | proof>');
    process.exit(1);
}
