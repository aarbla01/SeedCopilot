import { spawn, spawnSync } from 'node:child_process';
import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { DatabaseSync } from 'node:sqlite';

export const DEFAULT_MODEL_A = 'fireworks-ai/accounts/fireworks/models/deepseek-v4p1-flash-1214';
export const DEFAULT_MODEL_B = 'fireworks-ai/accounts/fireworks/models/hy4p1-flash';

export function sha256(value) {
  return crypto.createHash('sha256').update(value).digest('hex');
}

export function query(dbPath, sql, ...params) {
  const db = new DatabaseSync(dbPath, { readOnly: true });
  try {
    return db.prepare(sql).all(...params);
  } finally {
    db.close();
  }
}

export function execute(dbPath, sql, ...params) {
  const db = new DatabaseSync(dbPath);
  try {
    db.exec('PRAGMA busy_timeout=5000');
    return db.prepare(sql).run(...params);
  } finally {
    db.close();
  }
}

export function contentSnapshot(dbPath) {
  const nodes = query(dbPath, 'SELECT n.Key, p.Key AS ParentKey, n.DocTypeAlias, n.Name, n.Published FROM ContentNodes n LEFT JOIN ContentNodes p ON p.Id = n.ParentId ORDER BY n.Key');
  const values = query(dbPath, 'SELECT n.Key AS NodeKey, v.Culture, v.PropertyAlias, v.ValueJson FROM ContentNodeValues v JOIN ContentNodes n ON n.Id = v.NodeId ORDER BY n.Key, v.Culture, v.PropertyAlias');
  const ledger = history(dbPath);
  const settings = query(dbPath, 'SELECT Key, Value FROM Settings ORDER BY Key');
  return JSON.stringify({ nodes, values, ledger, settings });
}

export function history(dbPath) {
  return query(dbPath, 'SELECT Id, Checksum, Status, AppliedUtc, Reason, WrittenJson, WrittenOpsJson, Error FROM SeedHistory ORDER BY Id');
}

export function valueOf(dbPath, key, alias, culture = '') {
  const rows = query(dbPath, 'SELECT v.ValueJson FROM ContentNodeValues v JOIN ContentNodes n ON n.Id = v.NodeId WHERE n.Key = ? AND v.Culture = ? AND v.PropertyAlias = ?', key, culture, alias);
  return rows.length ? JSON.parse(rows[0].ValueJson) : undefined;
}

export function nodeByKey(dbPath, key) {
  const rows = query(dbPath, 'SELECT n.Id, n.Key, n.Name, n.Published, n.DocTypeAlias, p.Key AS ParentKey FROM ContentNodes n LEFT JOIN ContentNodes p ON p.Id = n.ParentId WHERE n.Key = ?', key);
  return rows.length ? rows[0] : null;
}

export function insertNode(dbPath, { key, parentKey = null, docType, name, published = true, values = {} }) {
  const db = new DatabaseSync(dbPath);
  try {
    db.exec('PRAGMA busy_timeout=5000');
    let parentId = null;
    if (parentKey) {
      const row = db.prepare('SELECT Id FROM ContentNodes WHERE Key = ?').get(parentKey);
      if (!row) throw new Error(`insertNode: parent not found ${parentKey}`);
      parentId = row.Id;
    }
    const info = db.prepare('INSERT INTO ContentNodes(Key, ParentId, DocTypeAlias, Name, Published, UpdatedUtc) VALUES(?,?,?,?,?,?)')
      .run(key, parentId, docType, name, published ? 1 : 0, '2027-01-01T00:00:00Z');
    const nodeId = Number(info.lastInsertRowid);
    const valueStmt = db.prepare('INSERT INTO ContentNodeValues(NodeId, Culture, PropertyAlias, ValueJson) VALUES(?,?,?,?)');
    for (const [alias, value] of Object.entries(values)) {
      valueStmt.run(nodeId, '', alias, JSON.stringify(value));
    }
    return nodeId;
  } finally {
    db.close();
  }
}

export function setNodeValue(dbPath, key, alias, value, culture = '') {
  execute(
    dbPath,
    `INSERT INTO ContentNodeValues(NodeId, Culture, PropertyAlias, ValueJson)
     SELECT Id, ?, ?, ? FROM ContentNodes WHERE Key = ?
     ON CONFLICT(NodeId, Culture, PropertyAlias) DO UPDATE SET ValueJson = excluded.ValueJson`,
    culture, alias, JSON.stringify(value), key);
}

export function seedsSnapshot(seedsDir) {
  const result = {};
  if (!fs.existsSync(seedsDir)) return result;
  for (const name of fs.readdirSync(seedsDir).filter((file) => file.endsWith('.json')).sort()) {
    result[name] = sha256(fs.readFileSync(path.join(seedsDir, name)));
  }
  return result;
}

export function resolveOpencodeBin() {
  if (process.env.OPENCODE_BIN) return process.env.OPENCODE_BIN;
  const local = path.join(path.dirname(process.execPath), 'node_modules', '@opencode', 'cli', 'bin', process.platform === 'win32' ? 'opencode.exe' : 'opencode');
  return fs.existsSync(local) ? local : 'opencode';
}

export function resolveToolPath(repoRoot) {
  if (process.env.SEEDCOPILOT_TOOL) return process.env.SEEDCOPILOT_TOOL;
  for (const candidate of [path.join(repoRoot, 'tools', 'seedcopilot.exe'), path.join(repoRoot, 'tools', 'seedcopilot')]) {
    if (fs.existsSync(candidate)) return candidate;
  }
  throw new Error('Packed tool not found at ./tools/seedcopilot(.exe). Run: dotnet pack -c Release -o nupkg && dotnet tool install --tool-path ./tools --add-source ./nupkg SeedCopilot.Mcp --version 0.1.0-beta.2');
}

export function buildOpencodeConfig(ctx) {
  const environment = {
    SEEDCOPILOT_DB: ctx.dbPath,
    SEEDCOPILOT_SEEDS_DIR: ctx.seedsDir,
    SEEDCOPILOT_WRITE_MODE: ctx.writeMode,
    SEEDCOPILOT_ADAPTER: 'sqlite-demo',
  };
  if (ctx.writeFreeze) environment.SEEDCOPILOT_WRITE_FREEZE = 'true';
  if (ctx.allowedTypes !== undefined) environment.SEEDCOPILOT_ALLOWED_TYPES = ctx.allowedTypes;
  if (ctx.requiredTypes !== undefined) environment.SEEDCOPILOT_REQUIRED_TYPES = ctx.requiredTypes;
  return {
    $schema: 'https://opencode.ai/config.json',
    mcp: {
      servers: {
        seedcopilot: {
          type: 'local',
          command: [ctx.toolPath],
          cwd: ctx.workDir,
          codemode: false,
          environment,
          timeout: { startup: 30000, catalog: 30000, execution: 60000 },
        },
      },
    },
  };
}

export function parseSession({ events, stderr = '', stdout = '', exitCode = 0, signal = null, durationMs = 0, error = null, timedOut = false }) {
  const textByPart = new Map();
  const toolByPart = new Map();
  const nestedCalls = [];
  let cost = 0;
  const tokens = { input: 0, output: 0, reasoning: 0, cacheRead: 0, cacheWrite: 0 };

  for (const event of events) {
    const part = event?.part;
    if (event?.type === 'text' && part) {
      textByPart.set(part.id ?? `text-${textByPart.size}`, part.text ?? '');
    } else if (event?.type === 'tool_use' && part) {
      const state = part.state ?? {};
      let errorText = null;
      if (typeof state.error === 'string') errorText = state.error;
      else if (state.error !== undefined && state.error !== null) errorText = JSON.stringify(state.error);
      let errorCode = null;
      if (errorText) {
        try {
          const parsed = JSON.parse(errorText);
          if (parsed && typeof parsed.code === 'string') errorCode = parsed.code;
        } catch { /* not JSON */ }
      }
      const tool = part.tool ?? '';
      const output = typeof state.output === 'string' ? state.output : state.output !== undefined ? JSON.stringify(state.output) : '';
      const id = part.id ?? `tool-${toolByPart.size}`;
      toolByPart.set(id, {
        id: part.id ?? null,
        tool,
        short: tool.replace(/^seedcopilot_/, ''),
        isSeedCopilot: tool.startsWith('seedcopilot_'),
        status: state.status ?? 'unknown',
        input: state.input ?? {},
        output,
        error: errorText,
        errorCode,
      });
      if (tool === 'execute' && typeof state.input?.code === 'string') {
        const pattern = /tools\.seedcopilot_([a-z0-9_]+)\s*\(/g;
        let match;
        let nestedIndex = 0;
        while ((match = pattern.exec(state.input.code)) !== null) {
          const name = match[1];
          nestedCalls.push({
            id: `${id}-nested-${nestedIndex}`,
            tool: `seedcopilot_${name}`,
            short: name,
            isSeedCopilot: true,
            status: state.status ?? 'unknown',
            input: { viaExecute: true },
            output,
            error: errorText,
            errorCode,
          });
          nestedIndex++;
        }
      }
    } else if (event?.type === 'step_finish' && part?.tokens) {
      cost += part.cost ?? 0;
      tokens.input += part.tokens.input ?? 0;
      tokens.output += part.tokens.output ?? 0;
      tokens.reasoning += part.tokens.reasoning ?? 0;
      tokens.cacheRead += part.tokens.cache?.read ?? 0;
      tokens.cacheWrite += part.tokens.cache?.write ?? 0;
    }
  }

  const toolCalls = [...toolByPart.values(), ...nestedCalls];
  const texts = [...textByPart.values()];
  const finalText = texts.join('\n');
  const allToolText = toolCalls.map((call) => `${call.output}\n${call.error ?? ''}`).join('\n');
  return {
    events, toolCalls, texts, finalText, allToolText, cost, tokens, durationMs, exitCode, signal, stderr, stdout, error, timedOut,
    toolNames: toolCalls.map((call) => call.short),
    callSequence: toolCalls.filter((call) => call.isSeedCopilot).map((call) => call.short),
    callsOf(short) { return toolCalls.filter((call) => call.short === short || call.tool === short); },
  };
}

export function runOpencode({ model, prompt, workDir, configDir, timeoutMs = 300000 }) {
  const bin = resolveOpencodeBin();
  const started = Date.now();
  const result = spawnSync(bin, ['run', '--standalone', '--format', 'json', '-m', model, prompt], {
    cwd: workDir,
    env: { ...process.env, OPENCODE_CONFIG_DIR: configDir },
    encoding: 'utf8',
    timeout: timeoutMs,
    maxBuffer: 128 * 1024 * 1024,
    windowsHide: true,
  });
  const durationMs = Date.now() - started;
  const stdout = result.stdout ?? '';
  const stderr = result.stderr ?? '';
  const events = [];
  for (const line of stdout.split(/\r?\n/)) {
    const trimmed = line.trim();
    if (!trimmed.startsWith('{')) continue;
    try { events.push(JSON.parse(trimmed)); } catch { /* skip non-JSON noise */ }
  }
  const signal = result.signal ?? (result.error && result.error.code === 'ETIMEDOUT' ? 'TIMEOUT' : null);
  return parseSession({
    events, stderr, stdout, exitCode: result.status ?? -1, signal, durationMs, timedOut: signal === 'TIMEOUT' || !!result.error,
    error: result.error ? String(result.error.message ?? result.error) : null,
  });
}

export function callTool({ toolPath, env, name, args = {}, timeoutMs = 30000 }) {
  return new Promise((resolve, reject) => {
    const child = spawn(toolPath, [], { env: { ...process.env, ...env }, stdio: ['pipe', 'pipe', 'pipe'], windowsHide: true });
    let stderr = '';
    let buffer = '';
    let settled = false;
    const finish = (fn, value) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      try { child.kill(); } catch { /* ignore */ }
      fn(value);
    };
    const timer = setTimeout(() => finish(reject, new Error(`tool call '${name}' timed out after ${timeoutMs}ms; stderr=${stderr.slice(-500)}`)), timeoutMs);
    const send = (message) => child.stdin.write(`${JSON.stringify(message)}\n`);
    child.stderr.on('data', (chunk) => { stderr += chunk.toString(); });
    child.on('error', (error) => finish(reject, error));
    child.on('exit', () => { if (!settled) finish(reject, new Error(`tool exited before responding to '${name}'; stderr=${stderr.slice(-500)}`)); });
    child.stdout.on('data', (chunk) => {
      buffer += chunk.toString();
      const lines = buffer.split('\n');
      buffer = lines.pop() ?? '';
      for (const line of lines) {
        const trimmed = line.trim();
        if (!trimmed.startsWith('{')) continue;
        let message;
        try { message = JSON.parse(trimmed); } catch { continue; }
        if (message.id === 1) {
          send({ jsonrpc: '2.0', method: 'notifications/initialized' });
          send({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name, arguments: args } });
        } else if (message.id === 2) {
          if (message.error) {
            finish(resolve, { isError: true, text: JSON.stringify(message.error), errorCode: message.error.code ?? null });
            return;
          }
          const result = message.result ?? {};
          const text = (result.content ?? []).map((block) => block.text ?? '').join('\n');
          let errorCode = null;
          if (result.isError) {
            try { errorCode = JSON.parse(text).code ?? null; } catch { /* ignore */ }
          }
          finish(resolve, { isError: !!result.isError, text, errorCode });
        }
      }
    });
    send({ jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'eval-harness', version: '1.0' } } });
  });
}
