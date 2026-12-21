import { LspConnection, type LspProcess } from './lspConnection.js';
import { DiagnosticStore, type LspDiagnosticData } from './diagnostics.js';
import { mapSymbols, type SymbolData } from './symbols.js';
import { requireTrusted } from './trust.js';
import type { AnalysisStatus } from './state.js';
import { isEditorPosition, mapCompletions, mapHover, type CompletionData, type EditorPosition, type EditorRange, type HoverData } from './editorFeatures.js';
import {mapReferenceLocations, mapPrepareRename, mapReferenceScopes, textHash, type ReferenceDocument,
  type ReferenceLocation, type ReferenceScope, type ReferenceScopeChoice} from './referenceFeatures.js';

export interface OpenDocument {
  uri: string;
  languageId: string;
  version: number;
  text: string;
}

interface TextChange {
  range: EditorRange;
  text: string;
}

function offsetAt(text: string, position: EditorPosition): number {
  if (!isEditorPosition(position)) return -1;
  const newline = /\r\n|\r|\n/g;
  for (let line = 0; line < position.line; line++) if (!newline.test(text)) return -1;
  const start = newline.lastIndex;
  const offset = start + position.character;
  if (offset > text.length || /[\r\n]/.test(text.slice(start, offset))) return -1;
  if (offset > 0 && /[\uD800-\uDBFF]/.test(text[offset - 1]!) && /[\uDC00-\uDFFF]/.test(text[offset]!)) return -1;
  return offset;
}

function verifiedChanges(previous: string, current: string, changes: readonly TextChange[]): TextChange[] | undefined {
  if (!changes.length || changes.length > 128) return undefined;
  const result: TextChange[] = [];
  for (const {range: {start, end}, text} of changes) {
    const from = offsetAt(previous, start);
    const to = offsetAt(previous, end);
    if (from < 0 || to < from) return undefined;
    previous = previous.slice(0, from) + text + previous.slice(to);
    result.push({
      range: { start: { line: start.line, character: start.character }, end: { line: end.line, character: end.character } },
      text,
    });
  }
  return previous === current ? result : undefined;
}

export interface LspClientOptions {
  serverCommand: string[];
  cwd: string;
  spawn: (command: string[], cwd: string) => LspProcess;
  debounceMs?: number;
  initializationOptions?: Record<string, unknown>;
  workspaceFolders?: {uri: string; name: string}[];
  referenceEditing?: boolean;
  isTrusted: () => boolean;
  onLog?: (line: string) => void;
  onState?: (state: string) => void;
  onCapabilities?: (result: unknown) => void;
  onAnalysisStatus?: (uri: string, state: 'ready' | 'unavailable', message: string, language: 'markdown' | 'mdx') => void;
  onDocumentStatusChanged?: (uri: string) => void;
}

/**
 * Editor-side LSP client. Connects file-scheme Markdown/MDX documents in the
 * target project, debounces change traffic, guards versions, and never runs
 * full-site builds, SSR, or user modules on keystrokes.
 */
export class LspClient {
  private connection: LspConnection | undefined;
  private child: LspProcess | undefined;
  private requestSequence = 1;
  private openGeneration = 0;
  private contextGeneration = 0;
  private bufferEpoch = 0;
  private readonly buffers = new Map<string, {
    version: number;
    generation: number;
    languageId: string;
    text: string;
    pending: (TextChange | {text: string})[] | null;
    timer: NodeJS.Timeout | undefined;
  }>();
  private readonly projectContexts = new Map<string, { projectId: string; folders: string[]; snapshot: unknown | null }>();
  private readonly analysisStatuses = new Map<string, AnalysisStatus>();
  private readonly store: DiagnosticStore;
  private readonly debounceMs: number;
  private started = false;
  private ready = false;

  constructor(
    private readonly options: LspClientOptions,
    private readonly diagnosticsSink: { set(uri: string, diagnostics: LspDiagnosticData[]): void; delete(uri: string): void; clear(): void },
  ) {
    const debounce = options.debounceMs ?? 0;
    this.debounceMs = Math.min(1000, Math.max(0, debounce));
    this.store = new DiagnosticStore(diagnosticsSink);
  }

  /** Starts the server and handshakes. One client per host: no double servers. */
  async start(): Promise<void> {
    requireTrusted(this.options.isTrusted(), 'start the language server');
    if (this.started) {
      return;
    }
    this.started = true;
    this.ready = false;
    const child = this.options.spawn(this.options.serverCommand, this.options.cwd);
    this.child = child;
    child.onStderr((chunk) => this.options.onLog?.(chunk.toString('utf8').trimEnd()));
    child.onExit(() => {
      if (this.child !== child) {
        return;
      }
      this.started = false;
      this.ready = false;
      this.child = undefined;
      this.connection = undefined;
      this.store.clearAll();
      this.clearAnalysisStatuses();
      this.options.onState?.('stopped');
    });
    const connection = new LspConnection(
      child,
      {
        onNotification: (method, params) => { if (this.connection === connection) this.onNotification(method, params); },
        onRequestError: (_id, code, message) => this.options.onLog?.(`LSP request failed: ${code} ${message}`),
      },
      (line) => this.options.onLog?.(line),
    );
    this.connection = connection;
    const id = this.nextId();
    const initialized = await connection.sendRequest<unknown>(id, 'initialize', {
      processId: null,
      workspaceFolders: this.options.workspaceFolders ?? null,
      capabilities: { textDocument: { publishDiagnostics: { versionSupport: true },
        ...(this.options.referenceEditing ? {rename: {prepareSupport: true, honorsChangeAnnotations: true}} : {}) },
        ...(this.options.referenceEditing ? {workspace: {workspaceEdit: {documentChanges: true,
          failureHandling: 'textOnlyTransactional', changeAnnotationSupport: {groupsOnLabel: true}},
          fileOperations: {willRename: false}}} : {}) },
      initializationOptions: this.options.initializationOptions ?? {},
    });
    if (this.child !== child || this.connection !== connection) {
      return;
    }
    this.options.onCapabilities?.(initialized);
    connection.sendNotification('initialized', {});
    this.ready = true;
    for (const context of this.projectContexts.values()) {
      connection.sendNotification('lithosharp/projectContext', { ...context, lithosharpContextGeneration: this.contextGeneration });
    }
    for (const [uri, buffer] of this.buffers) {
      buffer.pending = null;
      connection.sendNotification('textDocument/didOpen', {
        textDocument: { uri, languageId: buffer.languageId, version: buffer.version, text: buffer.text },
        lithosharpOpenGeneration: buffer.generation,
      });
    }
    this.options.onState?.('ready');
  }

  stop(): void {
    const connection = this.connection;
    const child = this.child;
    try {
      child?.closeStdin();
    } catch {
      // Stopping never throws past the client.
    }
    connection?.dispose();
    try {
      // EOF may be ignored. Terminate only this client's still-owned child;
      // a synchronous exit callback already clears it and needs no kill.
      if (child && this.child === child) {
        child.killTree();
      }
    } catch {
      // Local requests/state still settle when process termination fails.
    }
    this.ready = false;
    for (const buffer of this.buffers.values()) {
      buffer.pending = null;
      if (buffer.timer) {
        clearTimeout(buffer.timer);
        buffer.timer = undefined;
      }
    }
    this.store.clearAll();
    this.clearAnalysisStatuses();
    this.started = false;
    this.connection = undefined;
    this.child = undefined;
  }

  /** Only file-scheme Markdown/MDX belongs to the editing session. */
  static isSupported(uri: string, languageId: string): boolean {
    if (!uri.startsWith('file://')) {
      return false;
    }
    const language = languageId.toLowerCase();
    if (language === 'markdown' || language === 'mdx') {
      return true;
    }
    return uri.toLowerCase().endsWith('.md') || uri.toLowerCase().endsWith('.mdx');
  }

  didOpen(document: OpenDocument): void {
    if (!LspClient.isSupported(document.uri, document.languageId)) {
      return;
    }
    const existing = this.buffers.get(document.uri);
    if (existing?.version === document.version && existing.text === document.text && existing.languageId === document.languageId) {
      return;
    }
    if (existing?.timer) {
      clearTimeout(existing.timer);
    }
    if (!Number.isSafeInteger(this.openGeneration + 1)) {
      throw new Error('LSP document generation exhausted.');
    }
    const buffer = {
      version: document.version,
      generation: ++this.openGeneration,
      languageId: document.languageId,
      text: document.text,
      pending: null,
      timer: undefined,
    };
    this.buffers.set(document.uri, buffer);
    this.bufferEpoch++;
    if (existing) this.store.clear(document.uri);
    this.pendingStatus(document.uri);
    if (this.ready) {
      this.connection?.sendNotification('textDocument/didOpen', {
        textDocument: { uri: document.uri, languageId: document.languageId, version: document.version, text: document.text },
        lithosharpOpenGeneration: buffer.generation,
      });
    }
  }

  didChange(uri: string, version: number, text: string, changes?: readonly TextChange[]): void {
    const buffer = this.buffers.get(uri);
    if (!buffer || version <= buffer.version) {
      return;
    }
    const previous = buffer.text;
    const contiguous = version === buffer.version + 1;
    buffer.version = version;
    buffer.text = text;
    this.bufferEpoch++;
    this.store.clear(uri);
    this.pendingStatus(uri);
    if (!this.ready) {
      buffer.pending = null;
      return;
    }
    if (buffer.timer) {
      clearTimeout(buffer.timer);
    }
    const verified = contiguous && changes && verifiedChanges(previous, text, changes);
    if (verified) {
      buffer.pending ??= [];
      buffer.pending.push(...verified);
    } else {
      buffer.pending = [{text}];
    }
    if (!this.debounceMs || buffer.pending.length >= 128) {
      this.flush(uri);
      return;
    }
    buffer.timer = setTimeout(() => this.flush(uri), this.debounceMs);
    buffer.timer.unref?.();
  }

  /** Flushes a pending change immediately (used for save). */
  flush(uri: string): void {
    const buffer = this.buffers.get(uri);
    if (!buffer || !buffer.pending) {
      return;
    }
    if (buffer.timer) {
      clearTimeout(buffer.timer);
      buffer.timer = undefined;
    }
    const pending = buffer.pending;
    buffer.pending = null;
    if (!this.ready) {
      return;
    }
    this.connection?.sendNotification('textDocument/didChange', {
      textDocument: { uri, version: buffer.version },
      lithosharpOpenGeneration: buffer.generation,
      contentChanges: pending,
    });
  }

  watchedFileChanged(uri: string, type: 1 | 2 | 3): void {
    if (this.ready && this.options.isTrusted() && /(?:\.md|\/lithosharp\.json)$/i.test(uri))
      this.connection?.sendNotification('workspace/didChangeWatchedFiles', {changes: [{uri, type}]});
  }

  didSave(uri: string): void {
    const buffer = this.buffers.get(uri);
    if (!buffer || !this.ready) return;
    this.flush(uri);
    this.connection?.sendNotification('textDocument/didSave', {textDocument: {uri}, lithosharpOpenGeneration: buffer.generation});
  }

  didClose(uri: string): void {
    const buffer = this.buffers.get(uri);
    if (!buffer) {
      return;
    }
    if (buffer.timer) {
      clearTimeout(buffer.timer);
    }
    this.buffers.delete(uri);
    this.bufferEpoch++;
    this.store.clear(uri);
    this.analysisStatuses.delete(uri);
    this.options.onDocumentStatusChanged?.(uri);
    if (this.ready) {
      this.connection?.sendNotification('textDocument/didClose', {textDocument: {uri}, lithosharpOpenGeneration: buffer.generation});
    }
  }

  /** Clears diagnostics for a deleted, renamed-away, or project-switched document. */
  forget(uri: string): void {
    if (this.buffers.has(uri)) {
      this.didClose(uri);
    } else {
      this.store.clear(uri);
    }
  }

  requestSymbols(uri: string, onCancel?: (cancel: () => void) => void): Promise<SymbolData[]> {
    return this.requestCurrent(uri, 'textDocument/documentSymbol', {}, onCancel, mapSymbols, []);
  }

  requestCompletions(uri: string, position: EditorPosition, onCancel?: (cancel: () => void) => void): Promise<CompletionData[]> {
    if (!isEditorPosition(position)) return Promise.resolve([]);
    return this.requestCurrent(uri, 'textDocument/completion', { position }, onCancel, mapCompletions, []);
  }

  requestHover(uri: string, position: EditorPosition, onCancel?: (cancel: () => void) => void): Promise<HoverData | undefined> {
    if (!isEditorPosition(position)) return Promise.resolve(undefined);
    return this.requestCurrent(uri, 'textDocument/hover', { position }, onCancel, mapHover, undefined);
  }

  referenceDocuments(): ReadonlyMap<string, ReferenceDocument> {
    return new Map([...this.buffers].map(([uri, value]) => [uri, {uri, version: value.version, text: value.text}]));
  }

  referenceGuard(): () => boolean {
    const connection = this.connection, epoch = this.bufferEpoch, generation = this.contextGeneration;
    return () => this.ready && this.options.isTrusted() && this.connection === connection &&
      this.bufferEpoch === epoch && this.contextGeneration === generation;
  }

  async proofread(uri: string): Promise<number | undefined> {
    return this.requestCurrent<number | undefined>(uri, 'lithosharp/proofread', {}, undefined, value => {
      const count = (value as {count?: unknown} | null)?.count;
      return typeof count === 'number' && Number.isSafeInteger(count) && count >= 0 ? count : undefined;
    }, undefined, true);
  }

  requestQuickFixes(uri: string, range: EditorRange, onCancel: (cancel: () => void) => void): Promise<unknown> {
    return this.requestCurrent(uri, 'textDocument/codeAction', {range, context: {diagnostics: [], only: ['quickfix']}},
      onCancel, value => value, undefined, true);
  }

  requestReferenceScopes(uri: string, onCancel?: (cancel: () => void) => void): Promise<ReferenceScopeChoice[]> {
    const version = this.buffers.get(uri)?.version;
    return this.requestCurrent(uri, 'lithosharp/referenceScopes', {}, onCancel,
      value => mapReferenceScopes(value, version ?? -1), [], true);
  }

  requestDefinition(uri: string, position: EditorPosition, referenceScope: ReferenceScope,
    onCancel?: (cancel: () => void) => void): Promise<ReferenceLocation[]> {
    return this.referenceLocations(uri, position, referenceScope, 'textDocument/definition', {}, onCancel);
  }

  requestReferences(uri: string, position: EditorPosition, referenceScope: ReferenceScope, includeDeclaration: boolean,
    onCancel?: (cancel: () => void) => void): Promise<ReferenceLocation[]> {
    return this.referenceLocations(uri, position, referenceScope, 'textDocument/references', {context: {includeDeclaration}}, onCancel);
  }

  private referenceLocations(uri: string, position: EditorPosition, referenceScope: ReferenceScope, method: string,
    extra: Record<string, unknown>, onCancel?: (cancel: () => void) => void): Promise<ReferenceLocation[]> {
    if (!isEditorPosition(position)) return Promise.resolve([]);
    const documents = this.referenceDocuments();
    return this.requestCurrent(uri, method, {position, referenceScope, ...extra}, onCancel,
      value => mapReferenceLocations(value, documents), [], true);
  }

  requestPrepareRename(uri: string, position: EditorPosition, referenceScope: ReferenceScope,
    onCancel?: (cancel: () => void) => void): Promise<ReturnType<typeof mapPrepareRename>> {
    if (!isEditorPosition(position)) return Promise.resolve(undefined);
    return this.requestCurrent(uri, 'textDocument/prepareRename', {position, referenceScope}, onCancel, mapPrepareRename, undefined, true);
  }

  requestRenamePreview(uri: string, parameters: Record<string, unknown>, referenceScope: ReferenceScope,
    onCancel?: (cancel: () => void) => void): Promise<unknown> {
    return this.requestReferenceEdit(uri, 'lithosharp/previewRename', parameters, referenceScope, onCancel);
  }

  requestRename(uri: string, parameters: Record<string, unknown>, referenceScope: ReferenceScope,
    onCancel?: (cancel: () => void) => void): Promise<unknown> {
    if (!this.options.referenceEditing) return Promise.reject(new Error('Guarded reference editing is not enabled.'));
    return this.requestReferenceEdit(uri, 'textDocument/rename', parameters, referenceScope, onCancel);
  }

  private requestReferenceEdit(uri: string, method: string, parameters: Record<string, unknown>, referenceScope: ReferenceScope,
    onCancel?: (cancel: () => void) => void): Promise<unknown> {
    const text = this.buffers.get(uri)?.text;
    return this.requestCurrent(uri, method, {...parameters, referenceScope,
      expectedSourceTextHash: textHash(text ?? '')}, onCancel, value => value, undefined, true);
  }

  private async requestCurrent<T>(uri: string, method: string, parameters: Record<string, unknown>,
    onCancel: ((cancel: () => void) => void) | undefined, project: (value: unknown, text: string) => T, unavailable: T,
    workspaceGuard = false): Promise<T> {
    const buffer = this.buffers.get(uri);
    if (!buffer || !this.connection || !this.ready || !this.options.isTrusted()) {
      return unavailable;
    }
    const connection = this.connection;
    const version = buffer.version;
    const text = buffer.text;
    const contextGeneration = this.contextGeneration;
    const bufferEpoch = this.bufferEpoch;
    if (workspaceGuard) for (const openedUri of this.buffers.keys()) this.flush(openedUri);
    this.flush(uri);
    if (this.connection !== connection || !this.ready || !this.options.isTrusted() || this.buffers.get(uri) !== buffer ||
        buffer.version !== version || buffer.text !== text || this.contextGeneration !== contextGeneration ||
        workspaceGuard && this.bufferEpoch !== bufferEpoch) {
      return unavailable;
    }
    const id = this.nextId();
    const promise = connection.sendRequest<unknown>(id, method, {
      ...parameters, textDocument: { uri, ...(workspaceGuard ? {version} : {}) },
    });
    onCancel?.(() => connection.cancelRequest(id));
    const result = await promise;
    if (this.connection !== connection || !this.ready || !this.options.isTrusted() || this.buffers.get(uri) !== buffer ||
        buffer.version !== version || buffer.text !== text || this.contextGeneration !== contextGeneration ||
        workspaceGuard && this.bufferEpoch !== bufferEpoch) {
      return unavailable;
    }
    return project(result, text);
  }

  sendProjectContext(projectId: string, folders: string[], snapshot: unknown | null): void {
    if (!Number.isSafeInteger(this.contextGeneration + 1)) {
      throw new Error('LSP project context generation exhausted.');
    }
    this.contextGeneration += 1;
    this.store.clearAll();
    for (const uri of this.buffers.keys()) this.pendingStatus(uri);
    const context = { projectId, folders: [...folders], snapshot };
    this.projectContexts.set(projectId, context);
    if (this.ready) {
      this.connection?.sendNotification('lithosharp/projectContext', { ...context, lithosharpContextGeneration: this.contextGeneration });
    }
  }

  private onNotification(method: string, params: unknown): void {
    if (method === 'lithosharp/referenceStatus' && typeof params === 'object' && params !== null) {
      const status = params as Record<string, unknown>;
      const buffer = typeof status['uri'] === 'string' ? this.buffers.get(status['uri']) : undefined;
      if (buffer && status['version'] === buffer.version && status['lithosharpOpenGeneration'] === buffer.generation &&
          status['lithosharpContextGeneration'] === this.contextGeneration && status['scope'] === 'captured-static-markdown' &&
          Array.isArray(status['manualScopes']) && status['manualScopes'].every(item => typeof item === 'string'))
        this.options.onLog?.(`Captured static Markdown references (${String(status['collection'])}/${String(status['selectedVersion'])}/${String(status['locale'])}): ${String(status['state'])}. Remaining manual scope: ${status['manualScopes'].join('; ') || 'none reported'}.`);
      return;
    }
    if (method === 'lithosharp/analysisStatus' && typeof params === 'object' && params !== null) {
      const status = params as Record<string, unknown>;
      const buffer = typeof status['uri'] === 'string' ? this.buffers.get(status['uri']) : undefined;
      const language = status['language'];
      if (buffer && status['version'] === buffer.version && status['lithosharpOpenGeneration'] === buffer.generation &&
          status['lithosharpContextGeneration'] === this.contextGeneration && (language === 'markdown' || language === 'mdx') &&
          language === analysisLanguage(status['uri'] as string, buffer.languageId) &&
          (status['state'] === 'ready' || status['state'] === 'unavailable') && typeof status['message'] === 'string') {
        const uri = status['uri'] as string;
        const metadata: AnalysisStatus = { uri, version: buffer.version, language, state: status['state'], message: status['message'] };
        for (const key of ['projectStatus', 'schemaName', 'projectId', 'contextAcquiredAt'] as const) {
          if (typeof status[key] === 'string') metadata[key] = status[key];
        }
        if (Number.isSafeInteger(status['projectGeneration'])) metadata.projectGeneration = status['projectGeneration'] as number;
        // Scope is explicit producer evidence, never inferred from a schema name or MDX project context.
        const scope = status['schemaScope'];
        metadata.schemaScope = language === 'markdown' && (scope === 'built-in-binding' || scope === 'build-required' || scope === 'static-schema-build-required') ? scope : 'unknown';
        this.analysisStatuses.set(uri, metadata);
        this.options.onDocumentStatusChanged?.(uri);
        this.options.onAnalysisStatus?.(status['uri'] as string, status['state'], status['message'], language);
      }
      return;
    }
    if (method !== 'textDocument/publishDiagnostics' || typeof params !== 'object' || params === null) {
      return;
    }
    const record = params as { uri?: unknown; version?: unknown; diagnostics?: unknown; lithosharpOpenGeneration?: unknown; lithosharpContextGeneration?: unknown };
    if (typeof record.uri !== 'string' || !Array.isArray(record.diagnostics)) {
      return;
    }
    const buffer = this.buffers.get(record.uri);
    const version = typeof record.version === 'number' ? record.version : null;
    if (!buffer || version !== buffer.version ||
        record.lithosharpOpenGeneration !== buffer.generation ||
        record.lithosharpContextGeneration !== this.contextGeneration) {
      return;
    }
    const diagnostics: LspDiagnosticData[] = [];
    for (const item of record.diagnostics) {
      const mapped = mapDiagnostic(item);
      if (mapped) {
        diagnostics.push(mapped);
      }
    }
    this.store.publish(record.uri, version, diagnostics);
  }

  private nextId(): string {
    this.requestSequence += 1;
    return `lsp-${this.requestSequence}`;
  }

  getAnalysisStatus(uri: string): AnalysisStatus | undefined {
    return this.analysisStatuses.get(uri);
  }

  private pendingStatus(uri: string): void {
    const buffer = this.buffers.get(uri);
    const language = buffer && analysisLanguage(uri, buffer.languageId);
    if (!buffer || !language) return;
    this.analysisStatuses.set(uri, { uri, version: buffer.version, language, state: this.ready ? 'pending' : 'unparsed', message: '' });
    this.options.onDocumentStatusChanged?.(uri);
  }

  private clearAnalysisStatuses(): void {
    this.analysisStatuses.clear();
    for (const uri of this.buffers.keys()) this.options.onDocumentStatusChanged?.(uri);
  }
}

function analysisLanguage(uri: string, languageId: string): 'markdown' | 'mdx' | undefined {
  const language = languageId.toLowerCase();
  if (language === 'markdown' || language === 'mdx') {
    return language;
  }
  if (language.trim() !== '') {
    return undefined;
  }
  const path = uri.toLowerCase();
  return path.endsWith('.mdx') ? 'mdx' : path.endsWith('.md') ? 'markdown' : undefined;
}

function mapDiagnostic(item: unknown): LspDiagnosticData | null {
  if (typeof item !== 'object' || item === null) {
    return null;
  }
  const record = item as Record<string, unknown>;
  const range = record['range'];
  if (typeof range !== 'object' || range === null) {
    return null;
  }
  // IDs, source, severity, and positions pass through untouched: this side
  // never invents diagnostic identities.
  return {
    range: range as LspDiagnosticData['range'],
    severity: typeof record['severity'] === 'number' ? (record['severity'] as number) : 3,
    code: String(record['code'] ?? ''),
    source: String(record['source'] ?? 'lithosharp'),
    message: String(record['message'] ?? ''),
  };
}
