import assert from 'node:assert/strict';
import test from 'node:test';
import * as path from 'node:path';
import { resolveLanguageServerCommand } from '../../src/languageServer.js';

test('untrusted language server resolution ignores both CLI and override', async () => {
  assert.equal(await resolveLanguageServerCommand({isTrusted: false, envPath: ''}, 'evil.exe'), undefined);
});

test('empty setting starts the same CLI with its lsp subcommand', async () => {
  const explicitPath = path.resolve('package.json');
  assert.deepEqual(await resolveLanguageServerCommand({isTrusted: true, envPath: '', explicitPath}, '  '),
    {command: [explicitPath, 'lsp'], cwd: undefined});
  assert.equal(await resolveLanguageServerCommand({isTrusted: true, envPath: ''}, ''), undefined);
});

test('explicit executable remains authoritative and explicit DLL uses dotnet', async () => {
  const options = {isTrusted: true, envPath: ''};
  assert.deepEqual((await resolveLanguageServerCommand(options, ' custom server.exe '))?.command, ['custom server.exe']);
  assert.deepEqual((await resolveLanguageServerCommand(options, ' custom server.DLL '))?.command, ['dotnet', 'custom server.DLL']);
});
