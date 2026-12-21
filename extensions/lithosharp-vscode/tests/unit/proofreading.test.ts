import assert from 'node:assert/strict';
import test from 'node:test';
import { createFakeVscode, installFakeVscode } from './fakeVscode.js';
import type { LspClient } from '../../src/lspClient.js';

test('Yomiyasu fixes bind one text range to the original document, version, and editor session', async () => {
  for (const action of ['apply', 'changed', 'stale', 'restarted', 'reselected', 'untrusted', 'wrong-target']) {
    const fake = createFakeVscode();
    installFakeVscode(fake);
    const uri = 'file:///guide.md';
    const document = {
      uri: {scheme: 'file', toString: () => uri}, languageId: 'markdown', version: 4, isClosed: false,
      selected: '😀', getText(range?: unknown) { return range ? this.selected : '日本語😀'; },
    };
    const edits: unknown[] = [];
    const editor = {document, edit: async (update: (builder: unknown) => void) => {
      update({replace: (range: unknown, replacement: string) => edits.push({range, replacement})});
      return true;
    }};
    Object.assign(fake.window, {activeTextEditor: editor});
    const range = {start: {line: 0, character: 3}, end: {line: 0, character: 5}};
    const client = { requestQuickFixes: async () => [{
      kind: 'quickfix', title: 'Remove emoji', data: {expectedText: document.selected},
      edit: {documentChanges: [{
        textDocument: {uri: action === 'wrong-target' ? 'file:///other.md' : uri, version: document.version},
        edits: [{range, newText: ''}],
      }]},
    }] } as unknown as LspClient;
    let current = client;
    const {registerProofreading} = require('../../src/proofreading.js') as typeof import('../../src/proofreading.js');
    registerProofreading(async () => current, () => current, () => {});
    const provider = fake.editorProviders.get('proofreading') as {
      provideCodeActions(...args: unknown[]): Promise<{command: {command: string; arguments: string[]}}[]>;
    };
    const fixes = await provider.provideCodeActions(document, range, {diagnostics: [{code: 'LSPROOF001', source: 'lithosharp'}]},
      {isCancellationRequested: false, onCancellationRequested: () => ({dispose() {}})});
    if (action === 'wrong-target') { assert.deepEqual(fixes, []); continue; }
    assert.equal(fixes.length, 1);
    if (action === 'changed') document.selected = '🧪';
    if (action === 'stale') document.version++;
    if (action === 'restarted') current = {} as LspClient;
    if (action === 'reselected') Object.assign(fake.window, {activeTextEditor: {...editor, document: {...document}}});
    if (action === 'untrusted') fake.isTrusted = false;
    const command = fixes[0]!.command;
    await fake.commands.get(command.command)!(...command.arguments);
    await fake.commands.get(command.command)!(...command.arguments);
    assert.equal(edits.length, action === 'apply' ? 1 : 0);
  }
});
