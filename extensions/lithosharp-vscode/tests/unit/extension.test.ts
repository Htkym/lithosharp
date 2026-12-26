import assert from 'node:assert/strict';
import test from 'node:test';
import * as fs from 'node:fs';
import * as os from 'node:os';
import * as path from 'node:path';
import * as childProcess from 'node:child_process';
import { UntrustedWorkspaceError } from '../../src/trust.js';
import { createFakeVscode, installFakeVscode } from './fakeVscode.js';
import { fixturePath } from './helpers.js';

// eslint-disable-next-line @typescript-eslint/no-require-imports
function loadExtension(fake: ReturnType<typeof createFakeVscode>): typeof import('../../src/extension.js') {
  installFakeVscode(fake);
  // Fresh module per fake: the vscode binding happens at load time.
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const key = require.resolve('../../src/extension.js');
  delete require.cache[key];
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('../../src/extension.js') as typeof import('../../src/extension.js');
}

function folder(fsPath: string, name: string): { uri: { fsPath: string }; name: string } {
  return { uri: { fsPath }, name };
}

test('untrusted handler call executes nothing', async () => {
  const fake = createFakeVscode();
  const { selectProjectHandler } = loadExtension(fake);
  const calls: unknown[] = [];
  await assert.rejects(
    selectProjectHandler({
      isTrusted: false,
      folders: [],
      showQuickPick: async () => undefined,
      saveSelection: async () => {},
      cliPathSetting: '',
      envPath: '',
      probe: {
        calls: calls as never,
        run: async () => {
          calls.push(1);
          return { exit: 0, stdout: '' };
        },
      },
    }),
    UntrustedWorkspaceError,
  );
  assert.equal(calls.length, 0);
});

test('single project auto-selects and reports version', async () => {
  const fake = createFakeVscode();
  const { selectProjectHandler } = loadExtension(fake);
  const saved: { key: string; projectPath: string }[] = [];
  const calls: { command: string[]; cwd: string | undefined }[] = [];
  const bin = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'lithosharp-ext-'));
  const exe = path.join(bin, process.platform === 'win32' ? 'lithosharp.exe' : 'lithosharp');
  await fs.promises.writeFile(exe, '');
  const picked = await selectProjectHandler({
    isTrusted: true,
    folders: [folder(fixturePath('single'), 'single')],
    showQuickPick: async () => {
      throw new Error('must not prompt for one project');
    },
    saveSelection: async (key, projectPath) => {
      saved.push({ key, projectPath });
    },
    cliPathSetting: exe,
    envPath: '',
    probe: {
      calls,
      run: async (command, cwd) => {
        calls.push({ command, cwd });
        return { exit: 0, stdout: 'lithosharp 1.1.0' };
      },
    },
  });
  assert.equal(picked?.candidate.displayName, 'app');
  assert.equal(picked?.version, '1.1.0');
  assert.equal(saved.length, 1);
  assert.ok(saved[0]!.key.includes('single'));
  assert.equal(calls.length, 1);
});

test('same-name projects prompt with workspace identity', async () => {
  const fake = createFakeVscode();
  const { selectProjectHandler } = loadExtension(fake);
  let shown: { label: string; description: string }[] = [];
  const picked = await selectProjectHandler({
    isTrusted: true,
    folders: [folder(fixturePath('multi', 'a'), 'a'), folder(fixturePath('multi', 'b'), 'b')],
    showQuickPick: async (items) => {
      shown = items as { label: string; description: string }[];
      return items[1];
    },
    saveSelection: async () => {},
    cliPathSetting: '',
    envPath: '',
  });
  assert.equal(shown.length, 2);
  assert.equal(shown[0]!.label, shown[1]!.label);
  assert.notEqual(shown[0]!.description, shown[1]!.description);
  assert.equal(picked?.candidate.workspaceName, 'b');
});

test('activate wires disposables and deactivate cleans up', async () => {
  const fake = createFakeVscode();
  fake.folders = [];
  const { activate, deactivate } = loadExtension(fake);
  const subscriptions: { dispose(): void }[] = [];
  activate({ subscriptions } as never);
  assert.ok(subscriptions.length >= 12);
  for (const id of ['lithosharp.selectProject', 'lithosharp.build', 'lithosharp.startServer', 'lithosharp.stopServer', 'lithosharp.inspectSite', 'lithosharp.restartServer', 'lithosharp.openPreview', 'lithosharp.refreshPreview', 'lithosharp.openInBrowser']) {
    assert.ok(fake.commands.has(id), `missing command ${id}`);
  }
  deactivate();
  for (const subscription of subscriptions) {
    subscription.dispose();
  }
});

test('inspection status exposes four axes and routes only an explicitly selected next command', async () => {
  const fake = createFakeVscode();
  const { activate } = loadExtension(fake);
  const subscriptions: { dispose(): void }[] = [];
  activate({ subscriptions } as never);
  let builds = 0;
  fake.commands.set('lithosharp.build', async () => { builds++; });
  fake.pickedIndex = 1;
  try {
    await fake.commands.get('lithosharp.showStatus')!();
    assert.equal(builds, 1);
    const detail = fake.lines.find(line => line.includes('Project information:'))!;
    assert.match(detail, /Document analysis: not analysed/);
    assert.match(detail, /Inspection scope unknown/);
    assert.match(detail, /Explicit operation: not run/);
  } finally {
    for (const subscription of subscriptions) subscription.dispose();
  }
});

test('untrusted build and serve commands never execute', async () => {
  const fake = createFakeVscode();
  fake.isTrusted = false;
  const { activate } = loadExtension(fake);
  const subscriptions: { dispose(): void }[] = [];
  activate({ subscriptions } as never);
  for (const id of ['lithosharp.build', 'lithosharp.startServer', 'lithosharp.stopServer', 'lithosharp.inspectSite', 'lithosharp.preflight', 'lithosharp.restartServer']) {
    await assert.rejects(fake.commands.get(id)!(), UntrustedWorkspaceError);
  }
});

test('MCP discovery sees distinct same-name projects when extension activation completes', async () => {
  const fake = createFakeVscode();
  fake.folders = [folder(fixturePath('multi'), 'suite')];
  fake.isTrusted = true;
  fake.settings['cliPath'] = process.execPath;
  const subscriptions: { dispose(): void }[] = [];
  try {
    await loadExtension(fake).activate({ subscriptions } as never);
    const provider = fake.mcpProviders.get('lithosharp')!;
    const servers = await provider.provideMcpServerDefinitions({ isCancellationRequested: false });
    assert.equal(new Set(servers.map(server => server.label)).size, 2);
    assert.deepEqual(servers.map(server => server.args), ['a', 'b'].map(name => ['mcp', fixturePath('multi', name, 'site.csproj')]));
  } finally {
    for (const subscription of subscriptions) subscription.dispose();
  }
});

test('MCP registration and configuration follow workspace trust and detected projects', async () => {
  const fake = createFakeVscode();
  const root = fixturePath('single');
  fake.folders = [folder(root, 'single')];
  fake.isTrusted = false;
  fake.settings['cliPath'] = process.execPath;
  const subscriptions: { dispose(): void }[] = [];
  const copy = 'lithosharp.copyMcpConfiguration';
  loadExtension(fake).activate({ subscriptions } as never);
  try {
    assert.equal(fake.mcpProviders.size, 0);
    assert.equal(fake.commands.has(copy), false);
    fake.isTrusted = true;
    fake.trustListeners[0]!();
    await waitForPreflight(() => fake.mcpProviders.has('lithosharp'));
    const provider = fake.mcpProviders.get('lithosharp')!;
    const [server] = await provider.provideMcpServerDefinitions({ isCancellationRequested: false });
    assert.equal(server?.command, process.execPath);
    assert.deepEqual(server?.args, ['mcp', path.join(root, 'app.csproj')]);
    await fake.commands.get(copy)!();
    assert.deepEqual(JSON.parse(fake.clipboard), {
      servers: { lithosharp: { type: 'stdio', command: server.command, args: server.args } }
    });
    const pending = provider.provideMcpServerDefinitions({ isCancellationRequested: false });
    fake.folders = [];
    fake.folderListeners[0]!();
    assert.deepEqual(await pending, []);
    assert.equal(fake.mcpProviders.size, 0);
    assert.equal(fake.commands.has(copy), false);
  } finally {
    for (const subscription of subscriptions) subscription.dispose();
  }
});

test('configuration change refreshes the project state', async () => {
  const fake = createFakeVscode();
  fake.isTrusted = false;
  const { activate } = loadExtension(fake);
  const subscriptions: { dispose(): void }[] = [];
  activate({ subscriptions } as never);
  assert.equal(fake.configListeners.length, 1);
  fake.isTrusted = true;
  fake.folders = [folder(fixturePath('single'), 'single')];
  fake.configListeners[0]!({ affectsConfiguration: (section) => section === 'lithosharp' });
  const watch = Date.now();
  while (Date.now() - watch < 5000) {
    if (fake.statusText.some((text) => text.includes('select project'))) {
      break;
    }
    await new Promise((resolve) => setTimeout(resolve, 50));
  }
  assert.ok(fake.statusText.some((text) => text.includes('select project')));
});


/** A real LspClient/connection, with only worker discovery and process I/O controlled. */
async function delayedActivation(options: { nodeExecutable?: string; initializeError?: boolean; strictOutput?: boolean; holdSymbols?: boolean; holdFirstInitialize?: boolean; holdInitializeCommand?: string; exitOnClose?: boolean; onSymbolResponse?: () => void } = {}) {
  const fake = createFakeVscode();
  const diagnosticSets: { uri: string; diagnostics: unknown[] }[] = [];
  fake.languages.createDiagnosticCollection = () => ({
    set: (uri, diagnostics) => { diagnosticSets.push({ uri: String(uri), diagnostics }); },
    delete() {}, clear() {}, dispose() {},
  });
  if (options.strictOutput) {
    const create = fake.window.createOutputChannel;
    fake.window.createOutputChannel = (name) => {
      const channel = create(name);
      let closed = false;
      return { show() {}, appendLine: (line) => { if (closed) throw new Error('Channel has been closed'); channel.appendLine(line); },
        dispose: () => { closed = true; channel.dispose(); } };
    };
  }
  fake.settings['languageServerPath'] = '/first-language-server';
  if (options.nodeExecutable !== undefined) fake.settings['nodeExecutable'] = options.nodeExecutable;
  const document = { uri: { scheme: 'file', fsPath: '/note.md', toString: () => 'file:///note.md' },
    languageId: 'markdown', version: 1, isDirty: false, isClosed: false, getText: () => '# Heading\n' };
  fake.workspaceApi.textDocuments.push(document);
  let closeDocument: (value: typeof document) => void = () => {};
  let changeDocument: (event: { document: typeof document }) => void = () => {};
  let openDocument: (value: typeof document) => void = () => {};
  let saveDocument: (value: typeof document) => void = () => {};
  const events = fake.workspaceApi as unknown as Record<string, unknown>;
  events['onDidCloseTextDocument'] = (listener: typeof closeDocument) => {
    closeDocument = listener;
    return { disposed: false, dispose() {} };
  };
  events['onDidChangeTextDocument'] = (listener: typeof changeDocument) => { changeDocument = listener; return { dispose() {} }; };
  events['onDidOpenTextDocument'] = (listener: typeof openDocument) => { openDocument = listener; return { dispose() {} }; };
  events['onDidSaveTextDocument'] = (listener: typeof saveDocument) => { saveDocument = listener; return { dispose() {} }; };
  const heldInitialization: (() => void)[] = [];
  let provider: { provideDocumentSymbols(document: unknown, token: unknown): Promise<unknown[]> } | undefined;
  let completionProvider: { provideCompletionItems(document: unknown, position: unknown, token: unknown): Promise<unknown[]> } | undefined;
  let hoverProvider: { provideHover(document: unknown, position: unknown, token: unknown): Promise<unknown> } | undefined;
  fake.languages.registerCompletionItemProvider = (_selector, value) => {
    completionProvider = value as typeof completionProvider;
    return { disposed: false, dispose() {} };
  };
  fake.languages.registerHoverProvider = (_selector, value) => {
    hoverProvider = value as typeof hoverProvider;
    return { disposed: false, dispose() {} };
  };
  fake.languages.registerDocumentSymbolProvider = (_selector, value) => {
    provider = value as typeof provider;
    return { disposed: false, dispose() {} };
  };
  // Mutable CommonJS module bindings keep the actual editor/client call flow.
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const worker = require('../../src/worker.js') as typeof import('../../src/worker.js');
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const processModule = require('../../src/process.js') as typeof import('../../src/process.js');
  const originalResolve = worker.resolveWorker;
  const originalSpawn = processModule.spawnProcess;
  let entered!: () => void;
  const discoveryEntered = new Promise<void>((resolve) => { entered = resolve; });
  let release!: () => void;
  const discovery = new Promise<void>((resolve) => { release = resolve; });
  let discoveries = 0;
  worker.resolveWorker = async () => {
    if (++discoveries === 1) { entered(); await discovery; }
    return { source: 'none', directory: '', lockHash: null, ready: false };
  };
  type Message = { id?: number; method?: string; params?: { textDocument?: { uri: string; version: number; text?: string }; lithosharpOpenGeneration?: number; lithosharpContextGeneration?: number } };
  const spawns: { command: string[]; messages: Message[]; closed: boolean; exit(code: number | null): void }[] = [];
  processModule.spawnProcess = (command) => {
    const record = { command: [...command], messages: [] as Message[], closed: false,
      exit: (code: number | null) => { for (const listener of exits) listener(code); } };
    spawns.push(record);
    const stdout: ((chunk: Buffer) => void)[] = [];
    const exits: ((code: number | null) => void)[] = [];
    let contextGeneration = 0;
    return {
      pid: undefined,
      stdinWrite: (frame) => {
        const message = JSON.parse(frame.slice(frame.indexOf('{'))) as Message;
        record.messages.push(message);
        if (message.method === 'lithosharp/projectContext') {
          contextGeneration = message.params!.lithosharpContextGeneration!;
        }
        if (message.method === 'textDocument/didOpen') {
          const doc = message.params!.textDocument!;
          const body = JSON.stringify({ jsonrpc: '2.0', method: 'textDocument/publishDiagnostics', params: {
            uri: doc.uri, version: doc.version,
            lithosharpOpenGeneration: message.params!.lithosharpOpenGeneration,
            lithosharpContextGeneration: contextGeneration, diagnostics: [{ code: 'LIT001', message: `controlled-${doc.version}`,
              severity: 1, range: { start: { line: 0, character: 0 }, end: { line: 0, character: 1 } } }],
          } });
          const frame = Buffer.from('Content-Length: ' + Buffer.byteLength(body) + '\r\n\r\n' + body);
          for (const listener of stdout) listener(frame);
        }
        if (message.id !== undefined) {
          const result = message.method === 'initialize' ? { capabilities: {} }
            : message.method === 'textDocument/completion' ? [{ label: 'priority', kind: 10,
              documentation: { kind: 'plaintext', value: 'Priority [run](command:example)' },
              textEdit: { range: { start: { line: 0, character: 0 }, end: { line: 0, character: 2 } }, newText: 'priority: ' } }]
            : message.method === 'textDocument/hover' ? { contents: { kind: 'plaintext', value: 'Priority description' } } : [{
            name: 'Heading', kind: 3, range: { start: { line: 0, character: 0 }, end: { line: 0, character: 9 } },
            selectionRange: { start: { line: 0, character: 2 }, end: { line: 0, character: 9 } }, children: [],
          }];
          const body = JSON.stringify(options.initializeError && message.method === 'initialize'
            ? { jsonrpc: '2.0', id: message.id, error: { code: -32603, message: 'controlled initialize rejection' } }
            : { jsonrpc: '2.0', id: message.id, result });
          const response = Buffer.from('Content-Length: ' + Buffer.byteLength(body) + '\r\n\r\n' + body);
          const emit = () => { for (const listener of stdout) listener(response); };
          if ((options.holdFirstInitialize && record === spawns[0] || options.holdInitializeCommand === command[0]) && message.method === 'initialize'
            || options.holdSymbols && message.method === 'textDocument/documentSymbol') {
            heldInitialization.push(emit);
            return;
          }
          emit();
          if (message.method === 'textDocument/documentSymbol') options.onSymbolResponse?.();
        }
      },
      closeStdin: () => { record.closed = true; if (options.exitOnClose !== false) for (const listener of exits) listener(0); },
      onStdout: (fn) => { stdout.push(fn); }, onStderr: () => {},
      onExit: (fn) => { exits.push(fn); }, killTree: () => {},
    };
  };
  const subscriptions: { dispose(): void }[] = [];
  try {
    loadExtension(fake).activate({ subscriptions, extensionPath: '/extension', globalStorageUri: { fsPath: '/storage' } } as never);
    await discoveryEntered;
  } catch (error) {
    release(); worker.resolveWorker = originalResolve; processModule.spawnProcess = originalSpawn;
    throw error;
  }
  return { fake, document, spawns, release, provider: provider!, completionProvider: completionProvider!, hoverProvider: hoverProvider!, diagnosticSets,
    edit: () => { document.version++; changeDocument({ document }); },
    editDocument: (value: typeof document) => { changeDocument({ document: value }); },
    open: () => { openDocument(document); },
    save: () => { saveDocument(document); },
    dispose: () => { for (const item of subscriptions) item.dispose(); },
    closeDocument: () => { document.isClosed = true; fake.workspaceApi.textDocuments.length = 0; closeDocument(document); },
    cleanup: () => {
      release();
      for (const item of subscriptions) item.dispose();
      for (const emit of heldInitialization) emit();
      worker.resolveWorker = originalResolve;
      processModule.spawnProcess = originalSpawn;
    } };
}


for (const nodeExecutable of ['', ' /opt/locked Node/node ', ' C:\\locked Node\\node.exe ']) {
  test(`LSP initialize forwards only an explicit trusted external Node: ${nodeExecutable || 'default'}`, async () => {
    const host = await delayedActivation({ nodeExecutable });
    try {
      host.release();
      await new Promise<void>((resolve) => setImmediate(resolve));
      assert.equal(host.spawns.length, 1);
      const initialize = host.spawns[0]!.messages.find((message) => message.method === 'initialize');
      assert.ok(initialize);
      const options = (initialize.params as unknown as { initializationOptions: Record<string, unknown> }).initializationOptions;
      assert.deepEqual(options, nodeExecutable.trim() === '' ? {} : { nodeExecutable: nodeExecutable.trim() });
      assert.deepEqual(host.spawns[0]!.command, ['/first-language-server']);
    } finally { host.cleanup(); }
  });
}

for (const event of ['edit', 'open', 'save'] as const) {
  test(`unexpected LSP exit reconnects on ${event} and republishes current document diagnostics`, async () => {
    const host = await delayedActivation();
    try {
      host.release();
      await new Promise<void>(resolve => setImmediate(resolve));
      assert.equal(host.spawns.length, 1);
      host.spawns[0]!.exit(1);
      await new Promise<void>(resolve => setImmediate(resolve));
      assert.equal(host.spawns.length, 1, 'An exit must not trigger an automatic restart loop.');
      host[event]();
      await new Promise<void>(resolve => setImmediate(resolve));
      assert.equal(host.spawns.length, 2);
      const opened = host.spawns[1]!.messages.find(message => message.method === 'textDocument/didOpen');
      assert.equal(opened?.params?.textDocument?.version, host.document.version);
      assert.equal((host.diagnosticSets.at(-1)?.diagnostics[0] as { message: string })?.message, `controlled-${host.document.version}`);
      host.spawns[1]!.exit(1);
      await new Promise<void>(resolve => setImmediate(resolve));
      assert.equal(host.spawns.length, 2, 'Repeated failures wait for a new user request.');
    } finally { host.cleanup(); }
  });
}

test('an intended shutdown during disposal prevents edit-triggered LSP reconnection', async () => {
  const host = await delayedActivation();
  try {
    host.release();
    await new Promise<void>(resolve => setImmediate(resolve));
    host.dispose(); host.edit(); host.open(); host.save();
    await new Promise<void>(resolve => setImmediate(resolve));
    assert.equal(host.spawns.length, 1);
    assert.equal(host.spawns[0]!.closed, true);
  } finally { host.cleanup(); }
});


test('symbols completed immediately before cancellation are not returned to the editor', async () => {
  let cancelled = false;
  const listeners = new Set<() => void>();
  const host = await delayedActivation({ onSymbolResponse: () => {
    cancelled = true;
    for (const listener of listeners) listener();
  } });
  try {
    host.release();
    await new Promise<void>((resolve) => setImmediate(resolve));
    const token = {
      get isCancellationRequested() { return cancelled; },
      onCancellationRequested: (listener: () => void) => {
        listeners.add(listener);
        return { dispose: () => { listeners.delete(listener); } };
      },
    };
    assert.deepEqual(await host.provider.provideDocumentSymbols(host.document, token), []);
    assert.equal(host.spawns[0]!.messages.filter((message) => message.method === 'textDocument/documentSymbol').length, 1);
    assert.equal(listeners.size, 0);
  } finally { host.cleanup(); }
});

test('completion and hover providers forward owned edits and withdraw requests when trust is lost', async () => {
  const host = await delayedActivation();
  const token = { isCancellationRequested: false, onCancellationRequested: () => ({ dispose() {} }) };
  try {
    host.release();
    await new Promise<void>(resolve => setImmediate(resolve));
    const completions = await host.completionProvider.provideCompletionItems(host.document, { line: 0, character: 0 }, token);
    assert.equal(completions.length, 1);
    const item = completions[0] as { kind: number; insertText: string; range: { end: { character: number } }; documentation: { value: string } };
    assert.equal(item.kind, 9);
    assert.equal(item.insertText, 'priority: ');
    assert.equal(item.range.end.character, 2);
    assert.match(item.documentation.value, /command:example/);
    const hover = await host.hoverProvider.provideHover(host.document, { line: 0, character: 0 }, token) as { contents: { value: string }[] };
    assert.equal(hover.contents[0]!.value, 'Priority description');
    const sent = host.spawns[0]!.messages.length;
    host.fake.isTrusted = false;
    assert.deepEqual(await host.completionProvider.provideCompletionItems(host.document, { line: 0, character: 0 }, token), []);
    assert.equal(await host.hoverProvider.provideHover(host.document, { line: 0, character: 0 }, token), undefined);
    assert.equal(host.spawns[0]!.messages.length, sent);
  } finally { host.cleanup(); }
});

test('position provider cancellation settles during discovery without dispatching a request', async () => {
  const host = await delayedActivation();
  let cancelled = false;
  const listeners = new Set<() => void>();
  const token = { get isCancellationRequested() { return cancelled; }, onCancellationRequested: (listener: () => void) => {
    listeners.add(listener); return { dispose: () => listeners.delete(listener) };
  } };
  try {
    const pending = host.completionProvider.provideCompletionItems(host.document, { line: 0, character: 0 }, token);
    cancelled = true;
    for (const listener of listeners) listener();
    assert.deepEqual(await pending, []);
    assert.equal(listeners.size, 0);
    host.release();
    await new Promise<void>(resolve => setImmediate(resolve));
    assert.ok(!host.spawns.flatMap(spawn => spawn.messages).some(message => message.method === 'textDocument/completion'));
  } finally { host.cleanup(); }
});

test('initialization rejection stops its live client before a subsequent attempt', async () => {
  const host = await delayedActivation({ initializeError: true });
  try {
    host.release();
    await new Promise<void>((resolve) => setImmediate(resolve));
    assert.ok(host.fake.lines.some((line) => line.includes('controlled initialize rejection')));
    assert.equal(host.spawns[0]!.closed, true, 'Failed initialization must not abandon a live process.');
  } finally { host.cleanup(); }
});

test('disposing activation during discovery suppresses late startup and future requests', async () => {
  const host = await delayedActivation();
  try {
    host.dispose();
    host.release();
    await new Promise<void>((resolve) => setImmediate(resolve));
    assert.equal(host.spawns.length, 0, 'Discovery must not spawn a process after extension disposal.');
    const token = { isCancellationRequested: false, onCancellationRequested: () => ({ dispose() {} }) };
    assert.deepEqual(await host.provider.provideDocumentSymbols(host.document, token), []);
    assert.equal(host.spawns.length, 0);
  } finally { host.cleanup(); }
});


test('restart closes an initializing client before waiting for its handshake to settle', async () => {
  const host = await delayedActivation({ holdFirstInitialize: true });
  let restarted: Promise<unknown> | undefined;
  try {
    host.release();
    await new Promise<void>((resolve) => setImmediate(resolve));
    assert.equal(host.spawns.length, 1);
    assert.ok(host.spawns[0]!.messages.some((message) => message.method === 'initialize'));
    restarted = host.fake.commands.get('lithosharp.restartServer')!();
    await new Promise<void>((resolve) => setImmediate(resolve));
    assert.equal(host.spawns[0]!.closed, true, 'Pending initialize must not prevent restart from stopping its process.');
    await restarted;
    assert.equal(host.spawns.length, 2);
    assert.ok(host.spawns[1]!.messages.some((message) => message.method === 'textDocument/didOpen'));
  } finally {
    host.cleanup();
    await restarted;
  }
});


test('cancelled symbol provider settles before discovery while shared startup remains alive', async () => {
  const host = await delayedActivation();
  let pending: Promise<unknown[]> | undefined;
  try {
    let cancelled = false;
    const listeners = new Set<() => void>();
    const token = { get isCancellationRequested() { return cancelled; },
      onCancellationRequested: (listener: () => void) => {
        listeners.add(listener); return { dispose: () => { listeners.delete(listener); } };
      } };
    let settled = false;
    pending = host.provider.provideDocumentSymbols(host.document, token).then((result) => { settled = true; return result; });
    cancelled = true;
    for (const listener of listeners) listener();
    await new Promise<void>((resolve) => setImmediate(resolve));
    assert.equal(settled, true, 'Cancellation must settle the caller without waiting for shared startup.');
    assert.deepEqual(await pending, []);
    assert.equal(listeners.size, 0);
    host.release();
    await new Promise<void>((resolve) => setImmediate(resolve));
    assert.equal(host.spawns.length, 1, 'Caller cancellation must not cancel shared startup.');
    assert.ok(host.spawns[0]!.messages.some((message) => message.method === 'textDocument/didOpen'));
    assert.equal(host.spawns[0]!.messages.filter((message) => message.method === 'textDocument/documentSymbol').length, 0);
  } finally { host.cleanup(); await pending; }
});

test('restart settles initializing requests locally before the old process exits', async () => {
  const host = await delayedActivation({ holdFirstInitialize: true, exitOnClose: false });
  let restarted: Promise<unknown> | undefined;
  try {
    host.release();
    await new Promise<void>((resolve) => setImmediate(resolve));
    let settled = false;
    restarted = host.fake.commands.get('lithosharp.restartServer')!().then((result) => { settled = true; return result; });
    await new Promise<void>((resolve) => setImmediate(resolve));
    assert.equal(host.spawns[0]!.closed, true);
    assert.equal(settled, true, 'Restart must not depend on the stopped process exit event.');
    await restarted;
    assert.equal(host.spawns.length, 2);
  } finally { host.cleanup(); await restarted; }
});

test('closing a document during discovery suppresses its deferred didOpen', async () => {
  const host = await delayedActivation();
  try {
    host.closeDocument();
    host.release();
    await new Promise<void>((resolve) => setImmediate(resolve));
    assert.equal(host.spawns.length, 1);
    assert.ok(!host.spawns[0]!.messages.some((message) => message.method === 'textDocument/didOpen'),
      'A closed document must not be retained by the server after deferred startup.');
  } finally { host.cleanup(); }
});


test('disposal during initialize settles callers without writing to disposed output', async () => {
  const host = await delayedActivation({ holdFirstInitialize: true, exitOnClose: false, strictOutput: true });
  let pending: Promise<unknown[]> | undefined;
  try {
    host.release();
    await new Promise<void>((resolve) => setImmediate(resolve));
    const token = { isCancellationRequested: false, onCancellationRequested: () => ({ dispose() {} }) };
    pending = host.provider.provideDocumentSymbols(host.document, token);
    host.dispose();
    assert.deepEqual(await pending, []);
    assert.equal(host.spawns[0]!.closed, true);
  } finally { host.cleanup(); await pending?.catch(() => {}); }
});


test('restart during discovery suppresses the obsolete client before its held initialize', async () => {
  const host = await delayedActivation({ holdInitializeCommand: '/first-language-server', exitOnClose: false });
  let restarted: Promise<unknown> | undefined;
  try {
    host.fake.settings['languageServerPath'] = '/replacement-language-server';
    restarted = host.fake.commands.get('lithosharp.restartServer')!();
    host.release();
    await new Promise<void>((resolve) => setImmediate(resolve));
    assert.deepEqual(host.spawns.map((item) => item.command), [['/replacement-language-server']],
      'Superseded discovery must not create a client that can block restart in initialize.');
    await restarted;
    await new Promise<void>((resolve) => setImmediate(resolve));
    assert.ok(host.spawns[0]!.messages.some((message) => message.method === 'textDocument/didOpen'));
  } finally { host.cleanup(); await restarted; }
});


test('disposal settles ready pending symbols without writing to disposed output', async () => {
  const host = await delayedActivation({ holdSymbols: true, exitOnClose: false, strictOutput: true });
  let pending: Promise<unknown[]> | undefined;
  try {
    host.release();
    await new Promise<void>((resolve) => setImmediate(resolve));
    const token = { isCancellationRequested: false, onCancellationRequested: () => ({ dispose() {} }) };
    pending = host.provider.provideDocumentSymbols(host.document, token);
    await new Promise<void>((resolve) => setImmediate(resolve));
    assert.ok(host.spawns[0]!.messages.some((message) => message.method === 'textDocument/documentSymbol'));
    host.dispose();
    assert.deepEqual(await pending, []);
    assert.equal(host.spawns[0]!.closed, true);
  } finally { host.cleanup(); await pending?.catch(() => {}); }
});

async function waitForPreflight(probe: () => boolean | Promise<boolean>): Promise<void> {
  const started = Date.now();
  while (!await probe()) {
    assert.ok(Date.now() - started < 10000, 'Preflight fixture did not settle.');
    await new Promise(resolve => setTimeout(resolve, 20));
  }
}

test('late commands cannot cross project selection and detected input changes invalidate acquired context', async () => {
  const fake = createFakeVscode();
  const root = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'lithosharp-status-'));
  const a = path.join(root, 'a.csproj'); const b = path.join(root, 'b.csproj');
  const receipt = path.join(root, 'started'); const release = path.join(root, 'release'); const script = path.join(root, 'cli.cjs');
  await Promise.all([a, b].map(file => fs.promises.writeFile(file, '<Project><ItemGroup><PackageReference Include="LithoSharp" Version="2.1.3" /></ItemGroup></Project>')));
  await fs.promises.writeFile(script, `const fs=require('node:fs');const args=process.argv.slice(2);const project=args[1];
const finish=()=>console.log(JSON.stringify({schemaVersion:'1.1',success:true,exitCode:0,diagnostics:[],projectCoreVersion:'2.2.0',
buildPlan:[{inputs:[{key:'content.sourcePath',value:'intro.md'},{key:'content.schema',value:'document'}],artifacts:[{path:'intro.html',publicPath:'/intro.html'}]}]}));
if(project===${JSON.stringify(a)}){fs.writeFileSync(${JSON.stringify(receipt)},'started');const timer=setInterval(()=>{if(fs.existsSync(${JSON.stringify(release)})){clearInterval(timer);finish();}},20);}else finish();`);
  fake.folders = [folder(root, 'docs')]; fake.settings['cliPath'] = process.execPath; fake.settings['projectPath'] = a;
  const native = require('node:child_process') as { spawn: typeof childProcess.spawn }; const originalSpawn = native.spawn;
  let changed: ((uri: unknown) => void) | undefined;
  (fake.workspaceApi as unknown as Record<string, unknown>)['createFileSystemWatcher'] = () => ({ dispose() {},
    onDidChange: (callback: typeof changed) => { changed = callback; return { dispose() {} }; },
    onDidCreate: () => ({ dispose() {} }), onDidDelete: () => ({ dispose() {} }) });
  const subscriptions: { dispose(): void }[] = [];
  let pending: Promise<unknown> | undefined;
  try {
    native.spawn = ((command: string, args: string[], options: childProcess.SpawnOptions) =>
      originalSpawn(command, command === process.execPath ? [script, ...args] : args, options)) as typeof childProcess.spawn;
    loadExtension(fake).activate({ subscriptions } as never);
    await waitForPreflight(() => fake.statusText.some(text => text.includes('LithoSharp: a')));
    pending = fake.commands.get('lithosharp.build')!();
    await waitForPreflight(() => fs.promises.access(receipt).then(() => true, () => false));
    fake.settings['projectPath'] = b;
    fake.configListeners[0]!({ affectsConfiguration: section => section === 'lithosharp' });
    await waitForPreflight(() => fake.statusText.at(-1)?.includes('LithoSharp: b') === true);
    await fake.commands.get('lithosharp.inspectSite')!();
    assert.match(fake.statusText.at(-1)!, /LithoSharp: b.*inspect succeeded/);
    await fs.promises.writeFile(release, 'continue'); await pending;
    assert.match(fake.statusText.at(-1)!, /LithoSharp: b.*inspect succeeded/);
    assert.ok(!fake.lines.some(line => line.startsWith('build: succeeded; target ' + a)));
    changed?.({ fsPath: path.join(root, 'intro.md') });
    assert.match(fake.statusText.at(-1)!, /context needs refresh.*inspect succeeded/);
  } finally {
    await fs.promises.writeFile(release, 'continue');
    await pending?.catch(() => {});
    for (const subscription of subscriptions) subscription.dispose();
    native.spawn = originalSpawn;
  }
});

test('a .local ancestor does not hide unsaved project inputs or allow disk context adoption', async () => {
  const root = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'lithosharp-dirty-context-'));
  const projectRoot = path.join(root, '.local', 'project');
  await fs.promises.mkdir(projectRoot, { recursive: true });
  const project = path.join(projectRoot, 'site.csproj');
  const schemaFile = path.join(projectRoot, 'Schema.cs');
  const script = path.join(root, 'cli.cjs');
  await fs.promises.writeFile(project, '<Project><ItemGroup><PackageReference Include="LithoSharp" Version="2.2.0" /></ItemGroup></Project>');
  await fs.promises.writeFile(schemaFile, 'document');
  await fs.promises.writeFile(script, `const fs=require('node:fs');console.log(JSON.stringify({schemaVersion:'1.1',success:true,exitCode:0,diagnostics:[],projectCoreVersion:'2.2.0',
buildPlan:[{inputs:[{key:'content.sourcePath',value:'intro.md'},{key:'content.schema',value:fs.readFileSync(${JSON.stringify(schemaFile)},'utf8')}],artifacts:[{path:'intro.html',publicPath:'/intro.html'}]}]}));`);
  const host = await delayedActivation();
  const makeDocument = (file: string, dirty: boolean) => ({ uri: { scheme: 'file', fsPath: file,
    toString: () => host.fake.Uri.file(file).toString() }, languageId: 'csharp', version: 1,
    isDirty: dirty, isClosed: false, getText: () => 'custom' });
  let schemaText = 'custom';
  const schema = makeDocument(schemaFile, true);
  schema.getText = () => schemaText;
  host.fake.workspaceApi.textDocuments.push(schema,
    makeDocument(path.join(root, 'Unrelated.cs'), true), makeDocument(path.join(projectRoot, '.local', 'Generated.cs'), true));
  const native = require('node:child_process') as { spawn: typeof childProcess.spawn };
  const originalSpawn = native.spawn;
  const snapshots = () => host.spawns.flatMap(spawn => spawn.messages)
    .filter(message => message.method === 'lithosharp/projectContext')
    .map(message => (message.params as unknown as { snapshot: { schema: string } | null }).snapshot);
  try {
    native.spawn = ((command: string, args: string[], options: childProcess.SpawnOptions) =>
      originalSpawn(command, command === process.execPath ? [script, ...args] : args, options)) as typeof childProcess.spawn;
    host.fake.folders = [folder(projectRoot, 'site')];
    host.fake.settings['cliPath'] = process.execPath;
    host.fake.settings['projectPath'] = project;
    host.fake.configListeners[0]!({ affectsConfiguration: section => section === 'lithosharp' });
    host.release();
    await waitForPreflight(() => host.fake.statusText.at(-1)?.includes('LithoSharp: site') === true && host.spawns.length === 1);
    await host.fake.commands.get('lithosharp.inspectSite')!();
    assert.match(host.fake.statusText.at(-1)!, /context needs refresh.*inspect succeeded/);
    assert.equal(snapshots().filter(snapshot => snapshot !== null).length, 0,
      'A dirty input must block the initial context acquisition as well as replacement.');
    assert.equal(snapshots().at(-1), null);
    schemaText = 'document';
    schema.isDirty = false;
    await host.fake.commands.get('lithosharp.inspectSite')!();
    assert.equal(snapshots().at(-1)?.schema, 'document', 'Unrelated and excluded dirty files must not block acquisition.');
    schemaText = 'custom';
    schema.isDirty = true;
    schema.version++;
    host.editDocument(schema);
    assert.equal(snapshots().at(-1), null);
    for (const [command, outcome] of [['lithosharp.inspectSite', 'inspect'], ['lithosharp.build', 'build']] as const) {
      await host.fake.commands.get(command)!();
      assert.match(host.fake.statusText.at(-1)!, new RegExp(`context needs refresh.*${outcome} succeeded`));
      assert.equal(snapshots().filter(snapshot => snapshot !== null).length, 1,
        'Successful disk commands must not apply the saved schema over the unsaved input.');
      assert.equal(snapshots().at(-1), null);
      assert.equal(schema.isDirty, true, 'The command must not auto-save the buffer.');
    }
    assert.ok(host.fake.lines.some(line => line.includes('project input has unsaved changes')));
    await fs.promises.writeFile(schemaFile, schema.getText());
    schema.isDirty = false;
    await host.fake.commands.get('lithosharp.inspectSite')!();
    assert.equal(snapshots().at(-1)?.schema, 'custom');
    assert.ok(!host.fake.statusText.at(-1)!.includes('context needs refresh'));
  } finally {
    native.spawn = originalSpawn;
    host.cleanup();
  }
});

test('MDX preflight forwards the configured Node executable as one CLI argument', async () => {
  const fake = createFakeVscode();
  fake.folders = [folder(fixturePath('single'), 'single')];
  fake.settings['cliPath'] = process.execPath;
  fake.settings['nodeExecutable'] = process.execPath;
  const dir = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'lithosharp-preflight-node-'));
  const input = path.join(dir, 'saved.mdx'); const receipt = path.join(dir, 'args.json'); const script = path.join(dir, 'cli.cjs');
  await fs.promises.writeFile(input, '# Saved MDX\n');
  await fs.promises.writeFile(script, `const fs=require('node:fs');const args=process.argv.slice(2);
if(args[0]==='capabilities') console.log(JSON.stringify({schemaVersion:'1.0',success:true,exitCode:0,capabilities:[{name:'preflight-static-inputs',schemaVersion:'1.0',maturity:'Preview'}]}));
else {fs.writeFileSync(${JSON.stringify(receipt)},JSON.stringify(args));console.log(JSON.stringify({schemaVersion:'1.0',success:true,exitCode:0,diagnostics:[]}));}`);
  (fake.window as unknown as Record<string, unknown>)['activeTextEditor'] = { document: {
    uri: { scheme: 'file', fsPath: input, toString: () => 'file://' + input }, languageId: 'mdx', version: 1, isDirty: false, isClosed: false,
  } };
  fake.window.createOutputChannel = () => ({ appendLine: line => { fake.lines.push(line); }, show() {}, dispose() {} });
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const native = require('node:child_process') as { spawn: typeof childProcess.spawn };
  const originalSpawn = native.spawn;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const worker = require('../../src/worker.js') as typeof import('../../src/worker.js');
  const originalWorker = worker.resolveWorker;
  const subscriptions: { dispose(): void }[] = [];
  try {
    worker.resolveWorker = async () => ({ source: 'explicit', directory: path.join(dir, 'worker with spaces'), lockHash: 'locked', ready: true });
    native.spawn = ((command: string, args: string[], options: childProcess.SpawnOptions) =>
      originalSpawn(command, command === process.execPath ? [script, ...args] : args, options)) as typeof childProcess.spawn;
    loadExtension(fake).activate({ subscriptions, globalStorageUri: { fsPath: dir }, extensionPath: dir } as never);
    await waitForPreflight(() => fake.statusText.length > 0);
    await fake.commands.get('lithosharp.preflight')!('static');
    const args = JSON.parse(await fs.promises.readFile(receipt, 'utf8')) as string[];
    assert.equal(args[args.indexOf('--node-executable') + 1], process.execPath);
    assert.equal(args[args.indexOf('--worker-directory') + 1], path.join(dir, 'worker with spaces'));
    assert.ok(fake.lines.some(line => line.startsWith('Preflight static:')));
  } finally {
    for (const subscription of subscriptions) subscription.dispose();
    native.spawn = originalSpawn; worker.resolveWorker = originalWorker;
  }
});

test('waiting capability probes terminate real wrapper trees on repeat, workspace/configuration changes and disposal', async () => {
  const fake = createFakeVscode();
  fake.folders = [folder(fixturePath('single'), 'single')]; fake.settings['cliPath'] = process.execPath;
  const dir = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'lithosharp-capability-cancel-'));
  const script = path.join(dir, 'waiting-cli.cjs');
  await fs.promises.writeFile(script, `const fs=require('node:fs');const {spawn}=require('node:child_process');
const child=spawn(process.execPath,['-e','setInterval(()=>{},1000)'],{stdio:'ignore',windowsHide:true});
child.once('spawn',()=>fs.writeFileSync(process.argv[2],JSON.stringify({root:process.pid,child:child.pid})));setInterval(()=>{},1000);`);
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const native = require('node:child_process') as { spawn: typeof childProcess.spawn }; const originalSpawn = native.spawn;
  let count = 0; let outputDisposed = false;
  const subscriptions: { dispose(): void }[] = []; const pending: Promise<unknown>[] = [];
  fake.window.createOutputChannel = () => ({ appendLine: line => {
    assert.equal(outputDisposed, false, 'Cancelled probes must not write after disposal.'); fake.lines.push(line);
  }, show() {}, dispose: () => { outputDisposed = true; } });
  const exists = (file: string) => fs.promises.access(file).then(() => true, () => false);
  const alive = (pid: number): boolean => { try { process.kill(pid, 0); return true; } catch { return false; } };
  async function start(): Promise<{ promise: Promise<unknown>; root: number; child: number }> {
    const number = count + 1; const file = path.join(dir, `tree-${number}.json`);
    const promise = fake.commands.get('lithosharp.preflight')!('static'); pending.push(promise);
    await waitForPreflight(() => exists(file));
    return { promise, ...JSON.parse(await fs.promises.readFile(file, 'utf8')) };
  }
  async function stopped(tree: { promise: Promise<unknown>; root: number; child: number }): Promise<void> {
    await tree.promise; await waitForPreflight(() => !alive(tree.root) && !alive(tree.child));
  }
  try {
    native.spawn = ((command: string, args: string[], options: childProcess.SpawnOptions) => {
      if (command === process.execPath && args[0] === 'capabilities') {
        return originalSpawn(command, [script, path.join(dir, `tree-${++count}.json`)], options);
      }
      return originalSpawn(command, args, options);
    }) as typeof childProcess.spawn;
    loadExtension(fake).activate({ subscriptions } as never);
    await waitForPreflight(() => fake.statusText.length > 0);
    const first = await start(); const second = await start(); await stopped(first);
    let refreshed = fake.statusText.length;
    fake.folderListeners[0]!(); await stopped(second);
    await waitForPreflight(() => fake.statusText.length > refreshed);
    const third = await start(); refreshed = fake.statusText.length;
    fake.configListeners[0]!({ affectsConfiguration: section => section === 'lithosharp' }); await stopped(third);
    await waitForPreflight(() => fake.statusText.length > refreshed);
    const fourth = await start(); for (const subscription of subscriptions) subscription.dispose(); await stopped(fourth);
    assert.equal(count, 4);
    assert.ok(!fake.lines.some(line => line.startsWith('Preflight static:')));
  } finally {
    for (const subscription of subscriptions) subscription.dispose();
    native.spawn = originalSpawn; await Promise.allSettled(pending);
  }
});
