import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {once} from 'node:events';
import {createInterface} from 'node:readline';
import {spawn, spawnSync} from 'node:child_process';
import {existsSync, mkdirSync, mkdtempSync, readFileSync, renameSync, rmSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {dirname, join, resolve} from 'node:path';

const tool = resolve(process.argv[2]);
const root = mkdtempSync(join(tmpdir(), 'lithosharp-mcp-'));
const dist = join(root, 'dist');
const marker = join(root, 'executed');
const call = (name, args) => ({method: 'tools/call', params: {name, arguments: args}});
const verify = code => call('verify_csharp_snippet', {code});
const symbol = name => call('get_api_symbol', {symbol: name});
const section = (pathOrUrl, anchor) => call('get_section', {pathOrUrl, anchor});
const search = (query, limit = 2) => call('search_docs', {query, limit});

function run(args, input, offline = false) {
  const result = spawnSync(tool, args, {input, encoding: 'utf8', cwd: root, windowsHide: true, timeout: 120_000,
    env: offline ? {...process.env, PATH: ''} : process.env});
  assert.ifError(result.error);
  assert.equal(result.status, 0, result.stderr + result.stdout);
  return result.stdout;
}

const skillRoot = 'skill://lithosharp-query';
const skillEntry = skillRoot + '/SKILL.md';
const reference = skillRoot + '/references/api-examples.md';
const protocol = '2026-07-28';
const meta = {'io.modelcontextprotocol/protocolVersion':protocol, 'io.modelcontextprotocol/clientCapabilities':{}};

function skills(target, modern) {
  const request = (method, params = {}) => ({method,params:modern ? {...params,_meta:meta} : params});
  const read = uri => request('resources/read', {uri});
  const directory = uri => request('resources/directory/read', {uri});
  const commands = [
    modern ? request('server/discover') : request('initialize', {protocolVersion:'2025-11-25', capabilities:{}, clientInfo:{name:'test',version:'1'}}),
    request('skills/get', {uri:skillEntry}), request('skills/list'), request('resources/list'),
    directory(skillRoot), directory(skillRoot + '/references'), request('resources/templates/list'),
    read(skillEntry), read(reference), request('tools/list'),
    request('skills/get', {uri:reference}), read('file:///SKILL.md'), read(skillRoot + '/../SKILL.md'),
    read(skillRoot + '/other.md'), directory(skillEntry), directory(skillRoot + '/'), request('skills/list', {cursor:'next'})
  ];
  if (modern) commands.push({method:'skills/list',params:{}},
    {method:'server/discover',params:{_meta:{...meta,'io.modelcontextprotocol/protocolVersion':'unknown'}}});
  const input = commands.map((command,id) => JSON.stringify({jsonrpc:'2.0',id,...command})).join('\n') + '\n';
  const replies = run(['mcp', target], input, true).trimEnd().split('\n').map(line => JSON.parse(line));
  assert.equal(replies.length, commands.length);
  for (const [id, reply] of replies.entries()) {
    assert.equal(reply.id, id);
    if (id >= 10) {
      assert.equal(reply.error.code, modern && id === replies.length - 1 ? -32022 : -32602);
      continue;
    }
    assert.ok(reply.result, JSON.stringify(reply));
    if (modern) {
      assert.equal(reply.result.resultType, 'complete');
      assert.equal(reply.result._meta['io.modelcontextprotocol/serverInfo'].name, 'lithosharp');
      assert.ok(Number.isInteger(reply.result.ttlMs) && reply.result.ttlMs >= 0);
      if (commands[id].method === 'skills/list') assert.ok(reply.result.ttlMs > 0);
      assert.equal(reply.result.cacheScope, 'private');
    }
  }
  const [hello, direct, list, all, top, refs, templates, entry, example, tools] = replies.map(r => r.result);
  if (modern) assert.deepEqual(hello.supportedVersions, [protocol]);
  else assert.equal(hello.protocolVersion, '2025-11-25');
  assert.deepEqual(hello.capabilities.resources, {});
  assert.equal(hello.capabilities.extensions['io.modelcontextprotocol/skills'].directoryRead, true);
  assert.deepEqual(list.skills, [direct.skill]);
  assert.equal(direct.skill.uri, skillEntry);
  assert.equal(direct.skill.frontmatter.name, 'lithosharp-query');
  const uris = result => result.resources.map(f => f.uri).sort();
  assert.deepEqual(uris(direct.skill), [skillEntry, reference]);
  assert.deepEqual(uris(all), uris(direct.skill));
  assert.deepEqual(uris(top), [skillEntry, skillRoot + '/references']);
  assert.equal(top.resources.find(f => f.uri.endsWith('/references')).mimeType, 'inode/directory');
  assert.deepEqual(uris(refs), [reference]);
  assert.deepEqual(templates.resourceTemplates, []);
  for (const result of [entry, example]) {
    assert.equal(result.contents.length, 1);
    const file = result.contents[0];
    assert.equal(file.mimeType, 'text/markdown');
    const contents = Buffer.from(file.text);
    const expected = new URL('../skills/' + file.uri.slice('skill://'.length), import.meta.url);
    assert.deepEqual(contents, readFileSync(expected));
    assert.deepEqual(contents, readFileSync(join(dirname(tool), 'skills', file.uri.slice('skill://'.length))));
    const manifest = direct.skill.resources.find(f => f.uri === file.uri);
    assert.equal(manifest.size, contents.length);
    assert.equal(manifest.digest, 'sha256:' + createHash('sha256').update(contents).digest('hex'));
  }
  assert.ok(entry.contents[0].text.replaceAll('\r\n','\n').startsWith(
    '---\nname: lithosharp-query\ndescription: ' + direct.skill.frontmatter.description + '\n---\n'));
  assert.equal(example.contents[0].uri, reference);
  assert.deepEqual(tools.tools.map(t => t.name), ['search_docs', 'get_section', 'get_api_symbol']);
}

function session(target, allow, version, calls) {
  const requests = [
    {id: 'hello', method: 'initialize', params: {protocolVersion: version, capabilities: {}, clientInfo: {name:'test',version:'1'}}},
    {method: 'notifications/initialized'},
    {id: 1, method: 'tools/list'},
    ...calls.map((request, index) => ({...request, id: index + 2}))
  ];
  const input = '{\n' + requests.map(message => JSON.stringify({jsonrpc:'2.0', ...message})).join('\n') + '\n';
  const output = run(['mcp', target, '--max-tokens', '1000', ...allow ? ['--allow-compile'] : []], input, target === dist);
  const [invalid, hello, list, ...results] = output.trimEnd().split('\n').map(line => JSON.parse(line));
  assert.equal(invalid.error.code, -32700);
  assert.equal(invalid.id, null);
  assert.equal(hello.id, 'hello');
  assert.equal(hello.result.protocolVersion, version);
  assert.deepEqual(hello.result.capabilities.tools, {});
  assert.equal(list.id, 1);
  const tools = ['search_docs', 'get_section', 'get_api_symbol'];
  if (allow && target !== dist) tools.push('verify_csharp_snippet');
  assert.deepEqual(list.result.tools.map(t => t.name), tools);
  for (const {inputSchema} of list.result.tools) assert.equal(inputSchema.type, 'object');
  assert.equal(results.length, calls.length);
  return results.map((reply, index) => {
    assert.equal(reply.jsonrpc, '2.0');
    assert.equal(reply.id, index + 2);
    if (reply.error) return reply.error.code;
    assert.ok(!reply.result.isError, reply.result.content[0].text);
    const payload = JSON.parse(reply.result.content[0].text);
    if (version === '2025-06-18')
      assert.deepEqual(reply.result.structuredContent, Array.isArray(payload) ? {results: payload} : payload);
    else assert.equal(reply.result.structuredContent, undefined);
    return payload;
  });
}

async function inspectSession(target, inspect) {
  const child = spawn(tool, ['mcp', target], {cwd:root, windowsHide:true, timeout:120_000,
    env:target === dist ? {...process.env, PATH:''} : process.env});
  const closed = once(child, 'close');
  const replies = createInterface({input:child.stdout})[Symbol.asyncIterator]();
  let id = 0;
  async function query(request) {
    child.stdin.write(JSON.stringify({jsonrpc:'2.0', id:++id, ...request}) + '\n');
    const reply = JSON.parse((await replies.next()).value);
    assert.equal(reply.id, id);
    return reply.result;
  }
  try {
    await inspect(query);
  } finally {
    child.stdin.end();
    const [status] = await closed;
    assert.equal(status, 0);
  }
}

async function cachedSnapshot(query) {
  const ambiguous = await query(symbol('Widget.Create'));
  assert.equal(ambiguous.isError, true);
  for (const type of ['String','Int32'])
    assert.ok(ambiguous.content[0].text.includes('M:Demo.Widget.Create(System.' + type + ')'));
  const requests = [search('レイアウト作成'), section('intro.md', 'layout'), symbol('M:Demo.Widget.Create(System.String)'),
    symbol('O:POST webhook:orderCreated'), symbol('S:Item')];
  const before = [];
  for (const request of requests) {
    const response = await query(request);
    assert.ok(!response.isError, response.content[0].text);
    before.push(response);
  }
  const moved = join(root, 'moved');
  renameSync(dist, moved);
  try {
    for (const [i, request] of requests.entries()) assert.deepEqual(await query(request), before[i]);
  } finally {
    renameSync(moved, dist);
  }
}

try {
  mkdirSync(join(root, 'content'));
  mkdirSync(join(root, 'api'));
  mkdirSync(join(root, 'vault'));
  const put = (file, data) => writeFileSync(join(root, file), typeof data === 'string' ? data : JSON.stringify(data));
  put('lithosharp.json', '{');
  put('SKILL.md', 'Untrusted project skill');
  skills(root, true);
  assert.ok(!existsSync(dist));
  put('lithosharp.json', {site: {title:'Manual', baseUrl:'https://example.test/manual/'}, urlStyle:'clean',
    api: {projects:['api/Demo.csproj'], openapi:['api/items.json','api/hooks.json']}, bundles:[{path:'vault'}]});
  put('vault/index.md', '---\nokf_version: "0.3"\n---\n# Knowledge\n\n[Contract](contract.md#details)');
  put('vault/contract.md', '---\ntype: contract\nsharpdeps: {symbols: ["Widget.Create", "O:GET /v1/items"]}\n' +
    'sources: [{id: source, resource: "https://example.org/read"}]\n---\n# Contract\n\n## Details\n\n' +
    '> [!WARNING] Deprecated\n> See `Widget`.[^source]\n');
  put('vault/draft.md', '---\ntype: contract\nstatus: draft\nsharpdeps.symbols: [Widget.Create]\n---\n# Unpublished');
  const validation = JSON.parse(run(['okf', 'validate', '--input', 'vault', '--strict-lint', '--format', 'json']));
  assert.equal(validation.okf.state, 'Completed');
  assert.equal(validation.okf.conformance, 'Conformant');
  assert.deepEqual(validation.diagnostics, []);
  put('api/Demo.csproj', '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework><GenerateDocumentationFile>true</GenerateDocumentationFile></PropertyGroup></Project>');
  put('api/Widget.cs', 'namespace Demo;\npublic class Widget {\n/// <summary>Creates an item.</summary>\n/// <param name="value">Input string.</param>\npublic static string Create(string value) => value;\npublic static int Create(int number) => number;\n}');
  put('api/items.json', {openapi:'3.0.3', info:{title:'Items', version:'1'}, paths:{'/v1/items':{
    get:{summary:'List items', description:'Lists available items.', parameters:[{name:'limit',in:'query',schema:{type:'integer'}}],
      responses:{200:{description:'OK'}}}}}, components:{schemas:{Item:{type:'object',properties:{name:{type:'string'}}}}}});
  put('api/hooks.json', {openapi:'3.1.0', webhooks:{orderCreated:{post:{
    summary:'Order created', description:'Sent after checkout.',
    requestBody:{required:true, content:{'application/json':{
      schema:{$ref:'#/components/schemas/Order'}, examples:{complete:{value:{id:13}}}}}},
    responses:{202:{description:'Accepted'}, 422:{description:'Invalid order'}}
  }}}, components:{schemas:{Order:{type:'object', required:['id'], properties:{id:{type:'integer',examples:[13,42]}}}}}});
  put('content/intro.md', '---\nsharpdeps:\n  symbols:\n    - "T:Demo.Widget"\n    - "O:GET /v1/items"\n---\n# Intro\n\nStart here.\n\n## レイアウトを作る {#layout}\n\n新規作成します。\n\n### Save\n\nNested text.\n\n## Next\n\nOther steps.');
  for (let i = 0; i < 101; i++) put('content/guide' + i + '.md', '# Guide ' + i + '\n\n## Overview\n\nOrdinary text.');
  run(['build', root]);
  put('dist/lithosharp.json', '{');
  skills(dist, false);
  const [hits, intro, part, type, method, operation, schema, disabled, invalid, budget, symbolHits, overload] =
    session(dist, true, '2025-06-18', [
      search('レイアウト作成'), section('intro.md'), section('https://example.test/manual/intro/', 'layout'),
      symbol('Widget'), symbol('M:Demo.Widget.Create(System.String)'), symbol('O:GET /v1/items'), symbol('S:Item'),
      verify('int x = 1;'), search('Guide', 21), call('search_docs', {query:'Guide', maxTokens:10}), search('T:Demo.Widget'),
      symbol('M:Demo.Widget.Create(System.Int32)')
    ]);
  assert.equal(hits[0].anchor, 'layout');
  assert.equal(hits[0].sourcePath, 'intro.md');
  assert.match(intro.markdown, /Start here/);
  assert.doesNotMatch(intro.markdown, /Nested text/);
  assert.ok(intro.headings.some(item => item.id === 'layout'));
  assert.match(part.markdown, /Nested text/);
  assert.doesNotMatch(part.markdown, /Other steps/);
  assert.equal(type.symbol, 'T:Demo.Widget');
  assert.match(type.signature, /class Widget/);
  assert.ok(type.guides.some(g => g.sourcePath === 'intro.md'));
  assert.match(method.signature, /Create\(string value\)/);
  assert.match(method.description, /Creates an item/);
  assert.deepEqual(method.parameters, [{name:'value', description:'Input string.'}]);
  assert.match(overload.signature, /Create\(int number\)/);
  assert.deepEqual(overload.parameters, [{name:'number', description:''}]);
  assert.equal(operation.signature, 'GET /v1/items');
  for (const response of [type, method, operation]) {
    assert.ok(response.guides.some(g => g.sourcePath === 'knowledge/contract.md'));
    assert.ok(!response.guides.some(g => g.sourcePath === 'knowledge/draft.md'));
  }
  assert.equal(operation.parameters[0].name, 'limit');
  assert.equal(schema.symbol, 'S:Item');
  assert.match(schema.properties, /name.*optional[\s\S]*string/);
  assert.match(operation.responses, /200[\s\S]*OK/);
  const [hook, order] = session(dist, false, '2025-06-18', [symbol('O:POST webhook:orderCreated'), symbol('S:Order')]);
  assert.equal(hook.description, 'Sent after checkout.');
  assert.match(hook.requestBody, /## Request body[\s\S]*Required[\s\S]*application\/json[\s\S]*complete[\s\S]*13/);
  assert.ok(hook.requestBody.includes(order.url));
  assert.match(hook.responses, /## Responses[\s\S]*202[\s\S]*Accepted[\s\S]*422[\s\S]*Invalid order/);
  assert.match(order.properties, /id.*required[\s\S]*integer[\s\S]*13,42/);
  await inspectSession(dist, cachedSnapshot);
  const preview = join(root, 'preview');
  mkdirSync(join(preview, 'content'), {recursive:true});
  put('preview/lithosharp.json', {site:{title:'Preview', baseUrl:'https://example.test/preview/'}});
  await inspectSession(preview, async query => {
    for (const text of ['Original', 'Updated preview']) {
      put('preview/content/page.md', '# Page\n\n' + text);
      const response = await query(section('page.md'));
      assert.ok(!response.isError, response.content[0].text);
      assert.ok(JSON.parse(response.content[0].text).markdown.includes(text));
    }
  });
  assert.equal(disabled, -32601);
  assert.equal(invalid, -32602);
  assert.ok(budget.reduce((n, item) => n + item.estimatedTokens, 0) <= 10);
  assert.ok(symbolHits[0].symbols.includes('T:Demo.Widget'));
  assert.deepEqual(session(root, false, '2024-11-05', [verify('int x = 1;')]), [-32601]);
  const [valid, error, overview] = session(root, true, '2024-11-05', [
    verify('System.IO.File.WriteAllText(@' + JSON.stringify(marker.replaceAll('\\', '/')) + ', Demo.Widget.Create("test"));'),
    verify('int n = "bad";'), section('intro.md')
  ]);
  assert.equal(valid.compiles, true, JSON.stringify(valid.diagnostics));
  assert.ok(!existsSync(marker));
  assert.equal(error.compiles, false);
  assert.ok(error.diagnostics.some(d => d.code === 'CS0029' && d.line === 1));
  assert.deepEqual(overview, intro);
  const [project] = session(join(root, 'api', 'Demo.csproj'), true, '2025-06-18', [verify('int x = Demo.Widget.Create(2);')]);
  assert.equal(project.compiles, true, JSON.stringify(project.diagnostics));
  const metadata = JSON.parse(readFileSync(join(dist,'llms-index.json'), 'utf8'));
  const contract = metadata.find(entry => entry.sourcePath === 'knowledge/contract.md');
  assert.deepEqual(contract.symbols, ['O:GET /v1/items', 'Widget', 'Widget.Create']);
  const html = entry => readFileSync(join(dist, entry.mirror.replace(/\.md$/, '.html')), 'utf8');
  for (const key of contract.symbols) {
    const api = metadata.find(entry => entry.apiSymbols && Object.hasOwn(entry.apiSymbols, key));
    assert.ok(html(contract).includes('href="' + new URL(api.publicUrl).pathname + '" class="badge"'));
    assert.ok(html(api).includes('href="' + new URL(contract.publicUrl).pathname + '" class="badge"'));
  }
  put('dist/llms-index.json', metadata.map(({sourcePath, publicUrl, mirror, apiSymbols, apiParameters, ...legacy}) => legacy));
  const [legacy] = session(dist, false, '2024-11-05', [symbol('T:Demo.Widget')]);
  assert.equal(legacy.signature, type.signature);
  console.log('MCP stdio passed for project and offline output, four tools, denied compilation and Skills over MCP.');
} finally {
  rmSync(root, {recursive:true, force:true});
}
