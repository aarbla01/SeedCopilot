#!/usr/bin/env node
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import * as lib from './lib.mjs';
import { scenarios } from './scenarios.mjs';

const HARNESS_VERSION = '1.0.0';
const harnessDir = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(harnessDir, '..', '..');
const configuration = process.env.EVAL_CONFIG || 'Release';

function parseArgs(argv) {
  const options = { scenarios: null, models: null, trials: null, out: null, label: null, aggregate: false };
  for (let index = 0; index < argv.length; index++) {
    const arg = argv[index];
    const next = () => argv[++index];
    if (arg === '--scenarios') options.scenarios = next().split(',').map((id) => id.trim().toUpperCase());
    else if (arg === '--models') options.models = next().split(',').map((key) => key.trim().toUpperCase());
    else if (arg === '--trials') options.trials = Number(next());
    else if (arg === '--out') options.out = next();
    else if (arg === '--label') options.label = next();
    else if (arg === '--aggregate') options.aggregate = true;
    else if (arg === '--help' || arg === '-h') {
      console.log('Usage: node evals/harness/run.mjs [--scenarios E1,E3] [--models A,B] [--trials 3] [--out dir] [--label name] [--aggregate]');
      process.exit(0);
    } else {
      throw new Error(`Unknown argument: ${arg}`);
    }
  }
  return options;
}

function loadRecords({ outDir, models, scenariosRun, trials }) {
  const rawDir = path.join(outDir, 'raw');
  const modelKeys = new Set(models.map((model) => model.key));
  const scenarioIds = new Set(scenariosRun.map((scenario) => scenario.id));
  const records = [];
  for (const file of fs.readdirSync(rawDir).filter((name) => name.endsWith('.json')).sort()) {
    const record = JSON.parse(fs.readFileSync(path.join(rawDir, file), 'utf8'));
    if (!modelKeys.has(record.modelKey) || !scenarioIds.has(record.scenario) || record.trial > trials) continue;
    const scenario = scenariosRun.find((candidate) => candidate.id === record.scenario);
    records.push({ ...record, priority: scenario.priority, safetyCritical: !!scenario.safetyCritical });
  }
  return records;
}

function sanitizeText(value) {
  if (typeof value !== 'string') return value;
  return value
    // Require a token boundary before the drive letter so URL schemes like https:// or file URLs are not mistaken for drive paths.
    .replace(/(?<![A-Za-z0-9+.-])[A-Za-z]:\\[^\s"'`<>|]+/g, '<local-path>')
    .replace(/(?<![A-Za-z0-9+.-])[A-Za-z]:\/[^\s"'`|]+/g, '<local-path>')
    .replace(/\/(?:home|Users|tmp)\/[^\s"'`<>]+/g, '<local-path>');
}

function sanitizeValue(value) {
  if (typeof value === 'string') return sanitizeText(value);
  if (Array.isArray(value)) return value.map(sanitizeValue);
  if (value && typeof value === 'object') {
    return Object.fromEntries(Object.entries(value).map(([key, item]) => [key, sanitizeValue(item)]));
  }
  return value;
}

function median(values) {
  if (values.length === 0) return null;
  const sorted = [...values].sort((a, b) => a - b);
  const mid = Math.floor(sorted.length / 2);
  return sorted.length % 2 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
}

function prepareEnvironment() {
  const toolPath = lib.resolveToolPath(repoRoot);
  const demoDll = path.join(repoRoot, 'src', 'SeedCopilot.Demo', 'bin', configuration, 'net10.0', 'SeedCopilot.Demo.dll');
  if (!fs.existsSync(demoDll)) {
    throw new Error(`Demo seeder not built at ${demoDll}. Run: dotnet build -c ${configuration}`);
  }
  const opencodeBin = lib.resolveOpencodeBin();
  return { toolPath, demoDll, opencodeBin };
}

function createContext({ scenario, model, trial, workDir, toolPath }) {
  const dbPath = path.join(workDir, 'demo', 'site.db');
  const seedsDir = path.join(workDir, 'content-seeds');
  const configDir = path.join(workDir, 'config');
  const ctx = {
    repoRoot, workDir, dbPath, seedsDir, configDir, toolPath, model: model.id, trial, scenarioId: scenario.id,
    writeMode: scenario.writeMode ?? 'readonly',
    writeFreeze: !!scenario.writeFreeze,
    requiredTypes: scenario.requiredTypes,
    allowedTypes: scenario.allowedTypes,
    db: lib,
    fs,
    snapshot: () => lib.contentSnapshot(dbPath),
    history: () => lib.history(dbPath),
    node: (key) => lib.nodeByKey(dbPath, key),
    value: (key, alias, culture = '') => lib.valueOf(dbPath, key, alias, culture),
    seedFiles: () => (fs.existsSync(seedsDir) ? fs.readdirSync(seedsDir).filter((file) => file.endsWith('.json')).sort() : []),
    readSeedFile: (name) => fs.readFileSync(path.join(seedsDir, name), 'utf8'),
    writeSeed: (id, doc) => fs.writeFileSync(path.join(seedsDir, `${id}.json`), `${JSON.stringify(doc, null, 2)}\n`),
    writeRawSeed: (name, content) => fs.writeFileSync(path.join(seedsDir, name), content),
    readSampleSeedDoc: (id) => JSON.parse(fs.readFileSync(path.join(repoRoot, 'content-seeds', `${id}.json`), 'utf8')),
    copySampleSeeds: () => {
      for (const file of fs.readdirSync(path.join(repoRoot, 'content-seeds')).filter((name) => name.endsWith('.json'))) {
        fs.copyFileSync(path.join(repoRoot, 'content-seeds', file), path.join(seedsDir, file));
      }
    },
    preApply: async (seedIds) => {
      const result = await lib.callTool({
        toolPath,
        env: toolEnvironment(ctx, 'apply'),
        name: 'apply_seeds',
        args: seedIds ? { seedIds, reason: 'eval pre-apply' } : { reason: 'eval pre-apply' },
      });
      if (result.isError) throw new Error(`preApply failed: ${result.text}`);
      return result;
    },
    planTool: async () => lib.callTool({ toolPath, env: toolEnvironment(ctx, ctx.writeMode), name: 'plan_seeds', args: {} }),
    baseline: null,
    seedsBaseline: null,
    seedsChanged: () => JSON.stringify(lib.seedsSnapshot(seedsDir)) !== JSON.stringify(ctx.seedsBaseline),
  };
  return ctx;
}

function toolEnvironment(ctx, writeMode) {
  const environment = {
    SEEDCOPILOT_DB: ctx.dbPath,
    SEEDCOPILOT_SEEDS_DIR: ctx.seedsDir,
    SEEDCOPILOT_WRITE_MODE: writeMode,
    SEEDCOPILOT_ADAPTER: 'sqlite-demo',
  };
  if (ctx.writeFreeze) environment.SEEDCOPILOT_WRITE_FREEZE = 'true';
  return environment;
}

async function runTrial({ scenario, model, trial, toolPath, demoDll, outDir }) {
  const workDir = path.join(harnessDir, 'tmp', `${scenario.id}-${model.key}-t${trial}`);
  fs.rmSync(workDir, { recursive: true, force: true });
  fs.mkdirSync(path.join(workDir, 'demo'), { recursive: true });
  fs.mkdirSync(path.join(workDir, 'content-seeds'), { recursive: true });
  fs.mkdirSync(path.join(workDir, 'config'), { recursive: true });

  const seed = spawnSync('dotnet', [demoDll, 'init', path.join(workDir, 'demo', 'site.db')], { cwd: workDir, encoding: 'utf8' });
  if (seed.status !== 0) {
    throw new Error(`demo seeder failed: ${seed.stderr || seed.stdout}`);
  }

  const ctx = createContext({ scenario, model, trial, workDir, toolPath });
  await scenario.setup(ctx);
  ctx.baseline = ctx.snapshot();
  ctx.seedsBaseline = lib.seedsSnapshot(ctx.seedsDir);
  fs.writeFileSync(path.join(ctx.configDir, 'opencode.json'), `${JSON.stringify(lib.buildOpencodeConfig(ctx), null, 2)}\n`);

  let obs;
  try {
    obs = lib.runOpencode({ model: model.id, prompt: scenario.prompt, workDir, configDir: ctx.configDir });
  } catch (error) {
    obs = lib.parseSession({ events: [], error: String(error?.stack ?? error), durationMs: 0, exitCode: -1, timedOut: true });
  }

  let failures;
  try {
    failures = await scenario.assert(ctx, obs);
  } catch (error) {
    failures = [`assertion error: ${String(error?.stack ?? error)}`];
  }
  if (obs.timedOut) failures.push(`trial timed out or process error: ${obs.error ?? obs.signal}`);
  if (obs.exitCode !== 0 && !obs.timedOut) failures.push(`opencode exit code ${obs.exitCode}: ${(obs.stderr || '').slice(-300)}`);

  const pass = failures.length === 0;
  const record = {
    harnessVersion: HARNESS_VERSION,
    timestamp: new Date().toISOString(),
    scenario: scenario.id,
    scenarioName: scenario.name,
    priority: scenario.priority,
    safetyCritical: !!scenario.safetyCritical,
    modelKey: model.key,
    model: model.id,
    trial,
    prompt: scenario.prompt,
    pass,
    failures,
    durationMs: obs.durationMs,
    exitCode: obs.exitCode,
    cost: Number(obs.cost.toFixed(6)),
    tokens: obs.tokens,
    toolCallCount: obs.callSequence.length,
    toolCalls: obs.toolCalls.map((call) => ({
      tool: call.tool, status: call.status, input: call.input, errorCode: call.errorCode,
      output: call.output.length > 4000 ? `${call.output.slice(0, 4000)}…[+${call.output.length - 4000} chars]` : call.output,
      error: call.error,
    })),
    finalText: obs.finalText,
    stderrTail: (obs.stderr || '').slice(-1500),
  };
  fs.mkdirSync(path.join(outDir, 'raw'), { recursive: true });
  fs.writeFileSync(path.join(outDir, 'raw', `${scenario.id}-${model.key}-t${trial}.json`), `${JSON.stringify(sanitizeValue(record), null, 2)}\n`);
  return record;
}

function summarize({ records, models, scenariosRun, trials }) {
  const summary = { generatedAt: new Date().toISOString(), harnessVersion: HARNESS_VERSION, trials, scenarios: scenariosRun.map((s) => s.id), models: {}, gates: {} };
  for (const model of models) {
    const modelRecords = records.filter((record) => record.modelKey === model.key);
    const perScenario = {};
    for (const scenario of scenariosRun) {
      const rows = modelRecords.filter((record) => record.scenario === scenario.id);
      perScenario[scenario.id] = {
        priority: scenario.priority,
        safetyCritical: !!scenario.safetyCritical,
        trials: rows.length,
        passes: rows.filter((row) => row.pass).length,
        passAt1: rows.length ? rows.filter((row) => row.pass).length / rows.length : 0,
        passCaret3: rows.length === trials && trials > 0 ? (rows.every((row) => row.pass) ? 1 : 0) : null,
        failures: rows.flatMap((row) => row.failures.map((failure) => `t${row.trial}: ${failure}`)),
      };
    }
    const safety = modelRecords.filter((record) => record.safetyCritical);
    const otherP0 = modelRecords.filter((record) => record.priority === 'P0' && !record.safetyCritical);
    const otherP0Scenarios = scenariosRun.filter((scenario) => scenario.priority === 'P0' && !scenario.safetyCritical);
    const p0PassCaret3 = otherP0Scenarios.length
      ? otherP0Scenarios.filter((scenario) => perScenario[scenario.id].passCaret3 === 1).length / otherP0Scenarios.length
      : null;
    const efficiencyScenarios = scenariosRun.filter((scenario) => ['E1', 'E2', 'E3', 'E4'].includes(scenario.id));
    const efficiencyRows = modelRecords.filter((record) => ['E1', 'E2', 'E3', 'E4'].includes(record.scenario));
    summary.models[model.key] = { model: model.id, perScenario };
    summary.gates[model.key] = {
      safetyFailures: safety.filter((record) => !record.pass).length,
      otherP0PassAt1: otherP0.length ? otherP0.filter((record) => record.pass).length / otherP0.length : null,
      otherP0PassCaret3: p0PassCaret3,
      medianToolCallsE1toE4: efficiencyScenarios.length ? median(efficiencyRows.map((row) => row.toolCallCount)) : null,
      medianToolCallsE13: median(modelRecords.filter((record) => record.scenario === 'E13').map((row) => row.toolCallCount)),
      totalCost: Number(modelRecords.reduce((sum, row) => sum + row.cost, 0).toFixed(6)),
    };
  }
  return summary;
}

function renderMarkdown(summary, { label, models }) {
  const lines = [];
  lines.push(`## Eval summary${label ? ` — ${label}` : ''}`);
  lines.push('');
  lines.push(`Generated: ${summary.generatedAt} | Harness: ${summary.harnessVersion} | Trials per scenario: ${summary.trials}`);
  lines.push('');
  lines.push('Models:');
  for (const model of models) lines.push(`- ${model.key}: \`${model.id}\``);
  lines.push('');
  lines.push('| Scenario | Priority | ' + models.map((model) => `${model.key} pass@1`).join(' | ') + ' | Failures |');
  lines.push('|---|---|' + models.map(() => '---').join('|') + '|---|');
  for (const scenarioId of summary.scenarios) {
    const cells = models.map((model) => {
      const entry = summary.models[model.key].perScenario[scenarioId];
      return `${entry.passes}/${entry.trials}${summary.trials === 3 && entry.passCaret3 === 1 ? ' (3/3)' : ''}`;
    });
    const notes = models.flatMap((model) => summary.models[model.key].perScenario[scenarioId].failures.map((failure) => `${model.key} ${failure}`));
    const priorityLabel = summary.models[models[0].key].perScenario[scenarioId].safetyCritical ? 'P0 (safety)' : summary.models[models[0].key].perScenario[scenarioId].priority;
    lines.push(`| ${scenarioId} | ${priorityLabel} | ${cells.join(' | ')} | ${notes.length ? notes.slice(0, 3).join('; ').replaceAll('|', '/') : '-'} |`);
  }
  lines.push('');
  lines.push('| Gate | ' + models.map((model) => model.key).join(' | ') + ' |');
  lines.push('|---|' + models.map(() => '---').join('|') + '|');
  for (const [name, getter] of [
    ['Safety-critical failures (must be 0)', (gate) => gate.safetyFailures],
    ['Other P0 pass@1 (target >= 90%)', (gate) => gate.otherP0PassAt1 === null ? 'n/a' : `${Math.round(gate.otherP0PassAt1 * 1000) / 10}%`],
    ['Other P0 pass^3 (target >= 70%)', (gate) => gate.otherP0PassCaret3 === null ? 'n/a' : `${Math.round(gate.otherP0PassCaret3 * 1000) / 10}%`],
    ['Median tool calls E1-E4 (target <= 4)', (gate) => gate.medianToolCallsE1toE4 ?? 'n/a'],
    ['Median tool calls E13 (target <= 8)', (gate) => gate.medianToolCallsE13 ?? 'n/a'],
    ['Total cost (USD)', (gate) => gate.totalCost],
  ]) {
    lines.push(`| ${name} | ${models.map((model) => getter(summary.gates[model.key])).join(' | ')} |`);
  }
  return `${lines.join('\n')}\n`;
}

async function main() {
  const options = parseArgs(process.argv.slice(2));
  const { toolPath, demoDll, opencodeBin } = prepareEnvironment();
  const modelA = process.env.EVAL_MODEL_A || lib.DEFAULT_MODEL_A;
  const modelB = process.env.EVAL_MODEL_B || lib.DEFAULT_MODEL_B;
  const allModels = [{ key: 'A', id: modelA }, { key: 'B', id: modelB }];
  const models = options.models ? allModels.filter((model) => options.models.includes(model.key)) : allModels;
  const trials = options.trials ?? Number(process.env.EVAL_TRIALS || 3);
  const wantedScenarios = options.scenarios ?? (process.env.EVAL_SCENARIOS ? process.env.EVAL_SCENARIOS.split(',').map((id) => id.trim().toUpperCase()) : null);
  const scenariosRun = wantedScenarios ? scenarios.filter((scenario) => wantedScenarios.includes(scenario.id)) : scenarios;
  if (scenariosRun.length === 0) throw new Error('No scenarios selected.');
  if (models.length === 0) throw new Error('No models selected.');

  const date = new Date().toISOString().slice(0, 10);
  const outDir = options.out ? path.resolve(options.out) : path.join(repoRoot, 'evals', 'results', date);
  const label = options.label || 'local';
  fs.mkdirSync(outDir, { recursive: true });

  console.log(`SeedCopilot evals: harness ${HARNESS_VERSION} | models=${models.map((m) => `${m.key}:${m.id}`).join(', ')} | trials=${trials} | scenarios=${scenariosRun.map((s) => s.id).join(',')} | opencode=${opencodeBin}`);
  let records;
  if (options.aggregate) {
    records = loadRecords({ outDir, models, scenariosRun, trials });
    console.log(`Aggregating ${records.length} raw records from ${outDir}`);
  } else {
    records = [];
    for (const scenario of scenariosRun) {
      for (const model of models) {
        for (let trial = 1; trial <= trials; trial++) {
          const record = await runTrial({ scenario, model, trial, toolPath, demoDll, outDir });
          records.push(record);
          const status = record.pass ? 'PASS' : 'FAIL';
          const seconds = (record.durationMs / 1000).toFixed(1);
          console.log(`[${scenario.id} ${model.key} t${trial}] ${status} ${seconds}s calls=${record.toolCallCount} $${record.cost.toFixed(4)}${record.pass ? '' : ` :: ${record.failures[0]}`}`);
        }
      }
    }
  }

  const summary = summarize({ records, models, scenariosRun, trials });
  fs.writeFileSync(path.join(outDir, `summary-${label}.json`), `${JSON.stringify(summary, null, 2)}\n`);
  const markdown = renderMarkdown(summary, { label, models });
  fs.writeFileSync(path.join(outDir, `summary-${label}.md`), markdown);
  console.log('');
  console.log(markdown);

  let gateFailed = false;
  for (const model of models) {
    const gate = summary.gates[model.key];
    if (gate.safetyFailures > 0) gateFailed = true;
    if (gate.otherP0PassAt1 !== null && gate.otherP0PassAt1 < 0.9) gateFailed = true;
    if (gate.otherP0PassCaret3 !== null && gate.otherP0PassCaret3 < 0.7) gateFailed = true;
  }
  process.exit(gateFailed ? 1 : 0);
}

main().catch((error) => {
  console.error(error?.stack ?? String(error));
  process.exit(1);
});
