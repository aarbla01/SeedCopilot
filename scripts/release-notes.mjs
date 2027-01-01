#!/usr/bin/env node
// Extracts the CHANGELOG.md section for a version/tag (e.g. v0.1.0-beta.2 or 0.1.0-beta.2).
// Used by the release workflow to validate and set GitHub Release notes.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const raw = process.argv[2];
if (!raw) {
  console.error('usage: node scripts/release-notes.mjs <version-or-tag>');
  process.exit(2);
}
const version = raw.replace(/^v/i, '');
const changelog = fs.readFileSync(path.join(repoRoot, 'CHANGELOG.md'), 'utf8').replace(/\r\n/g, '\n');
const lines = changelog.split('\n');
const start = lines.findIndex((line) => line.startsWith(`## [${version}]`));
if (start < 0) {
  console.error(`CHANGELOG.md has no section "## [${version}]". Add one before releasing ${raw}.`);
  process.exit(1);
}
let end = lines.length;
for (let index = start + 1; index < lines.length; index++) {
  if (lines[index].startsWith('## [')) { end = index; break; }
}
const body = lines.slice(start + 1, end).join('\n').trim();
if (!body) {
  console.error(`CHANGELOG.md section for ${version} is empty.`);
  process.exit(1);
}
const footer = [
  '',
  '---',
  `- Package: https://www.nuget.org/packages/SeedCopilot.Mcp/${version}`,
  `- Full changelog: https://github.com/aarbla01/SeedCopilot/blob/main/CHANGELOG.md`,
  `- Install: \`dotnet tool install -g SeedCopilot.Mcp --version ${version}\``,
].join('\n');
process.stdout.write(`${body}\n${footer}\n`);
