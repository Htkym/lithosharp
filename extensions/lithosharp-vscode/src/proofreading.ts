import * as vscode from 'vscode';
import {randomUUID} from 'node:crypto';
import {mapEditorRange} from './editorFeatures.js';
import type {LspClient} from './lspClient.js';

interface Fix {
  version: number;
  range: vscode.Range;
  expected: string;
  replacement: string;
  owner: LspClient;
}

const object = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null;

export function registerProofreading(
  ensureClient: () => Promise<LspClient | undefined>,
  current: () => LspClient | undefined,
  log: (text: string) => void,
): vscode.Disposable[] {
  const actions = new WeakMap<vscode.TextDocument, Map<string, Fix>>();
  const available = (document: vscode.TextDocument): boolean => vscode.workspace.isTrusted &&
    !document.isClosed && document.languageId === 'markdown' && document.uri.scheme === 'file';
  const apply = 'lithosharp.applyProofreadingFix';
  return [
    vscode.commands.registerCommand('lithosharp.proofread', async () => {
      const document = vscode.window.activeTextEditor?.document;
      if (!document || !available(document)) return;
      const version = document.version;
      try {
        const client = await ensureClient();
        if (!client || current() !== client || !available(document) || document.version !== version) return;
        const uri = document.uri.toString();
        client.didOpen({uri, languageId: document.languageId, version, text: document.getText()});
        const count = await client.proofread(uri);
        if (current() === client && available(document) && count !== undefined && document.version === version)
          log('Yomiyasu findings for ' + document.uri.fsPath + ': ' + count);
      } catch (error) {
        if (current() && available(document)) void vscode.window.showWarningMessage(String(error));
      }
    }),
    vscode.languages.registerCodeActionsProvider({scheme: 'file', language: 'markdown'}, {
      async provideCodeActions(document, selection, context, token) {
        if (!available(document) || token.isCancellationRequested ||
            !context.diagnostics.some(item => item.code === 'LSPROOF001' && item.source === 'lithosharp')) return [];
        const client = current();
        if (!client) return [];
        const version = document.version;
        const uri = document.uri.toString();
        const {start, end} = selection;
        const pending = new Map<string, Fix>();
        actions.set(document, pending);
        let cancel: (() => void) | undefined;
        const subscription = token.onCancellationRequested(() => cancel?.());
        try {
          const raw = await client.requestQuickFixes(uri, {
            start: {line: start.line, character: start.character}, end: {line: end.line, character: end.character},
          }, callback => { cancel = callback; if (token.isCancellationRequested) callback(); });
          if (!available(document) || current() !== client || actions.get(document) !== pending || token.isCancellationRequested ||
              document.version !== version || !Array.isArray(raw)) return [];
          const result: vscode.CodeAction[] = [];
          for (const action of raw) {
            if (!object(action) || action.kind !== 'quickfix' || !object(action.edit) || !object(action.data) ||
                typeof action.title !== 'string' || typeof action.data.expectedText !== 'string' ||
                !Array.isArray(action.edit.documentChanges) || action.edit.documentChanges.length !== 1) continue;
            const change = action.edit.documentChanges[0];
            if (!object(change) || !object(change.textDocument) || change.textDocument.uri !== uri ||
                change.textDocument.version !== version || !Array.isArray(change.edits) || change.edits.length !== 1) continue;
            const edit = change.edits[0];
            if (!object(edit) || typeof edit.newText !== 'string') continue;
            const bounds = mapEditorRange(edit.range, document.getText());
            if (!bounds) continue;
            const range = new vscode.Range(bounds.start.line, bounds.start.character, bounds.end.line, bounds.end.character);
            if (document.getText(range) !== action.data.expectedText) continue;
            const key = randomUUID();
            pending.set(key, {version, range, expected: action.data.expectedText, replacement: edit.newText, owner: client});
            const fix = new vscode.CodeAction(action.title, vscode.CodeActionKind.QuickFix);
            fix.command = {title: action.title, command: apply, arguments: [key]};
            result.push(fix);
          }
          return result;
        } finally {
          subscription.dispose();
        }
      },
    }),
    vscode.commands.registerCommand(apply, async (key: string) => {
      const editor = vscode.window.activeTextEditor;
      if (!editor || !available(editor.document)) return;
      const document = editor.document;
      const fix = actions.get(document)?.get(key);
      if (!fix || current() !== fix.owner || document.version !== fix.version || document.getText(fix.range) !== fix.expected) return;
      actions.delete(document);
      if (!await editor.edit(builder => builder.replace(fix.range, fix.replacement)))
        log('The proofreading edit is stale. Run LithoSharp: Proofread again.');
    }),
  ];
}
