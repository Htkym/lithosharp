import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join, resolve} from 'node:path';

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

try {
  mkdirSync(join(root, 'content'));
  mkdirSync(join(root, 'api'));
  const put = (file, data) => writeFileSync(join(root, file), typeof data === 'string' ? data : JSON.stringify(data));
  put('lithosharp.json', {site: {title:'Manual', baseUrl:'https://example.test/manual/'}, urlStyle:'clean',
    api: {projects:['api/Demo.csproj'], openapi:['api/items.json']}});
  put('api/Demo.csproj', '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework><GenerateDocumentationFile>true</GenerateDocumentationFile></PropertyGroup></Project>');
  put('api/Widget.cs', 'namespace Demo;\npublic class Widget {\n/// <summary>Creates an item.</summary>\n/// <param name="value">Input string.</param>\npublic static string Create(string value) => value;\npublic static int Create(int number) => number;\n}');
  put('api/items.json', {openapi:'3.0.3', info:{title:'Items', version:'1'}, paths:{'/v1/items':{
    get:{summary:'List items', description:'Lists available items.', parameters:[{name:'limit',in:'query',schema:{type:'integer'}}],
      responses:{200:{description:'OK'}}}}}, components:{schemas:{Item:{type:'object',properties:{name:{type:'string'}}}}}});
  put('content/intro.md', '---\nsharpdeps:\n  symbols:\n    - "T:Demo.Widget"\n    - "O:GET /v1/items"\n---\n# Intro\n\nStart here.\n\n## レイアウトを作る {#layout}\n\n新規作成します。\n\n### Save\n\nNested text.\n\n## Next\n\nOther steps.');
  for (let i = 0; i < 101; i++) put('content/guide' + i + '.md', '# Guide ' + i + '\n\n## Overview\n\nOrdinary text.');
  run(['build', root]);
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
  assert.equal(operation.parameters[0].name, 'limit');
  assert.equal(schema.symbol, 'S:Item');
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
  put('dist/llms-index.json', metadata.map(({sourcePath, publicUrl, mirror, apiSymbols, apiParameters, ...legacy}) => legacy));
  const [legacy] = session(dist, false, '2024-11-05', [symbol('T:Demo.Widget')]);
  assert.equal(legacy.signature, type.signature);
  console.log('MCP stdio passed for both protocol versions, project and offline output, four tools and denied compilation.');
} finally {
  rmSync(root, {recursive:true, force:true});
}
