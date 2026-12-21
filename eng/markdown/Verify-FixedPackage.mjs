import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { inflateRawSync } from 'node:zlib';

const directory = path.dirname(fileURLToPath(import.meta.url));
const repository = 'https://github.com/Htkym/syntamark';
const api = 'https://api.github.com/repos/Htkym/syntamark';
const frameworks = ['net10.0', 'net11.0', 'netstandard2.0'];
const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const json = file => JSON.parse(fs.readFileSync(path.join(directory, file), 'utf8'));
const nugetUrl = version => 'https://api.nuget.org/v3-flatcontainer/syntamark/' + version + '/syntamark.' + version + '.nupkg';

function requireTarget(version) {
  assert(/^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/.test(version) &&
    version === json('../version-matrix.json').syntamarkTarget, 'Require the exact stable Syntamark target');
}

function zip(bytes) {
  const entries = new Map(), names = new Set();
  const earliest = Math.max(0, bytes.length - 65557);
  let end = bytes.length - 22;
  while (end >= earliest && bytes.readUInt32LE(end) !== 0x06054b50) end--;
  assert(end >= earliest, 'ZIP directory missing');
  const count = bytes.readUInt16LE(end + 10);
  assert(count <= 4096, 'ZIP entry limit exceeded');
  let offset = bytes.readUInt32LE(end + 16), total = 0;
  for (let i = 0; i < count; i++) {
    assert(bytes.readUInt32LE(offset) === 0x02014b50, 'Invalid ZIP entry');
    const flags = bytes.readUInt16LE(offset + 8), method = bytes.readUInt16LE(offset + 10);
    const compressed = bytes.readUInt32LE(offset + 20), size = bytes.readUInt32LE(offset + 24);
    const length = bytes.readUInt16LE(offset + 28);
    const name = bytes.toString('utf8', offset + 46, offset + 46 + length);
    const local = bytes.readUInt32LE(offset + 42);
    assert(!name.startsWith('/') && !name.includes('\\') && !name.includes(':') && !name.split('/').includes('..'), 'Unsafe ZIP path');
    const normalized = name.normalize('NFC').toLowerCase();
    assert(!names.has(normalized), 'Duplicate ZIP path');
    names.add(normalized);
    assert((flags & 1) === 0 && [0, 8].includes(method) && size < 8 * 1024 * 1024, 'Unsupported ZIP format or size');
    total += size;
    assert(total <= 64 * 1024 * 1024, 'ZIP inflated-byte limit exceeded');
    assert(bytes.readUInt32LE(local) === 0x04034b50, 'Invalid ZIP local entry');
    const start = local + 30 + bytes.readUInt16LE(local + 26) + bytes.readUInt16LE(local + 28);
    const data = bytes.subarray(start, start + compressed);
    const payload = method === 8 ? inflateRawSync(data, { maxOutputLength: 8 * 1024 * 1024 }) : data;
    assert(payload.length === size, 'ZIP entry length mismatch');
    entries.set(name, payload);
    offset += 46 + length + bytes.readUInt16LE(offset + 30) + bytes.readUInt16LE(offset + 32);
  }
  return entries;
}

function assemblyHashes(entries) {
  const assemblies = [...entries.keys()].filter(name => /\.dll$/i.test(name));
  assert.deepEqual(assemblies.sort(), frameworks.map(tfm => 'lib/' + tfm + '/Syntamark.dll'), 'Unexpected Syntamark assembly set');
  return Object.fromEntries(frameworks.map(tfm => [tfm, sha(entries.get('lib/' + tfm + '/Syntamark.dll'))]));
}

export function verifyFixedPackage(file, manifest = json('component.json'), bytes = fs.readFileSync(file),
    archive = fs.readFileSync(path.join(directory, 'publication-artifact.zip'))) {
  const { componentVersion: version, sourceCommit, fileName } = manifest;
  requireTarget(version);
  assert(manifest.packageId === 'Syntamark' && fileName === 'Syntamark.' + version + '.nupkg' &&
    path.basename(file) === fileName, 'Unexpected Syntamark package identity');
  assert(manifest.sourceRepository === repository && /^[0-9a-f]{40}$/.test(sourceCommit), 'Invalid Syntamark provenance');
  for (const id of [manifest.producerRunId, manifest.producerArtifactId, manifest.publishRunId]) {
    assert(Number.isSafeInteger(id) && id > 0, 'Missing producer or publication identity');
  }
  assert(bytes.length === manifest.byteLength && sha(bytes) === manifest.sha256, 'NuGet archive bytes differ');
  assert.equal(sha(archive), manifest.producerArtifactSha256, 'Producer archive bytes differ');
  const artifacts = zip(archive);
  assert(artifacts.size === 1 && artifacts.has(fileName), 'Expected a single Syntamark package from CI');
  const original = artifacts.get(fileName);
  assert.equal(sha(original), manifest.releaseSha256, 'CI package differs from the GitHub release');
  const expected = zip(original), published = zip(bytes);
  assert(!expected.has('.signature.p7s') && published.get('.signature.p7s')?.length &&
    published.size === expected.size + 1, 'Expected only a NuGet signature to be added');
  for (const [name, payload] of expected) {
    assert(published.has(name) && published.get(name).equals(payload), 'NuGet package differs from CI at ' + name);
  }
  const nuspec = published.get('Syntamark.nuspec')?.toString();
  assert(nuspec && !nuspec.includes('<!') && nuspec.includes('<id>Syntamark</id>') &&
    nuspec.includes('<version>' + version + '</version>') && !/<dependency\s/.test(nuspec), 'Syntamark package metadata differs');
  const source = nuspec.match(/<repository\s+([^>]+)>/)?.[1] ?? '';
  const attributes = Object.fromEntries([...source.matchAll(/(type|url|commit)="([^"]*)"/g)].map(m => [m[1], m[2]]));
  assert(attributes.type === 'git' && attributes.url === repository && attributes.commit === sourceCommit, 'Syntamark repository metadata differs');
  assert.deepEqual(assemblyHashes(published), manifest.assemblySha256, 'Syntamark assembly hashes differ');
  for (const name of ['Syntamark.LICENSE.txt', 'Unicode.LICENSE.txt', 'WHATWG.LICENSE.txt']) {
    const entry = name === 'Syntamark.LICENSE.txt' ? 'LICENSE' : 'licenses/' + name;
    assert(published.get(entry)?.equals(fs.readFileSync(path.join(directory, '../../licenses', name))), 'License differs from Syntamark at ' + entry);
  }
}

async function download(url) {
  const isGithub = url.startsWith(api + '/');
  const headers = { 'User-Agent': 'LithoSharp-Syntamark-verifier', Accept: isGithub ? 'application/vnd.github+json' : 'application/octet-stream' };
  const token = process.env.GH_TOKEN || process.env.GITHUB_TOKEN;
  if (isGithub && token) headers.Authorization = 'Bearer ' + token;
  const response = await fetch(url, { headers });
  assert(response.ok, 'Official publication unavailable: ' + url + ' HTTP ' + response.status);
  const chunks = [];
  let size = 0;
  for await (const chunk of response.body) {
    size += chunk.length;
    assert(size <= 16 * 1024 * 1024, 'Official publication exceeds archive limit');
    chunks.push(chunk);
  }
  return Buffer.concat(chunks);
}

const github = async endpoint => JSON.parse((await download(api + endpoint)).toString());

async function publishedRelease(version, producerRunId, publishRunId) {
  requireTarget(version);
  const tag = 'v' + version;
  const [ref, release, ci, publish] = await Promise.all([
    github('/git/ref/tags/' + tag), github('/releases/tags/' + tag),
    github('/actions/runs/' + producerRunId), github('/actions/runs/' + publishRunId)
  ]);
  assert(ref.ref === 'refs/tags/' + tag && release.tag_name === tag && !release.draft && !release.prerelease, 'Stable release tag missing');
  let object = ref.object;
  for (let depth = 0; object.type === 'tag'; depth++) {
    assert(depth < 8 && /^[0-9a-f]{40}$/.test(object.sha), 'Invalid annotated tag');
    object = (await github('/git/tags/' + object.sha)).object;
  }
  assert(object.type === 'commit' && /^[0-9a-f]{40}$/.test(object.sha), 'Invalid source tag commit');
  for (const [run, id, branch, event, workflow] of [
    [ci, producerRunId, 'main', 'push', 'component.yml'],
    [publish, publishRunId, tag, 'workflow_dispatch', 'publish-nuget.yml']
  ]) {
    assert(run.id === id && run.head_sha === object.sha && run.status === 'completed' && run.conclusion === 'success' &&
      run.head_branch === branch && run.event === event && run.path === '.github/workflows/' + workflow,
      'Syntamark release requires a successful matching run of ' + workflow);
  }
  const fileName = 'Syntamark.' + version + '.nupkg';
  const assets = release.assets.filter(asset => asset.name === fileName);
  assert(assets.length === 1 && /^sha256:[0-9a-f]{64}$/.test(assets[0].digest), 'Release asset digest unavailable');
  return { fileName, sourceCommit: object.sha, releaseSha256: assets[0].digest.slice(7) };
}

export async function verifyPublishedStable(manifest) {
  const { componentVersion: version, producerRunId, publishRunId } = manifest;
  const release = await publishedRelease(version, producerRunId, publishRunId);
  assert(release.sourceCommit === manifest.sourceCommit && release.releaseSha256 === manifest.releaseSha256,
    'Published source or GitHub release differs from the verified CI package');
  assert.equal(sha(await download(nugetUrl(version))), manifest.sha256, 'Selected archive differs from official NuGet.org');
}

async function stage(version, ci, publish, digest, output) {
  requireTarget(version);
  assert(/^[1-9]\d*$/.test(ci) && /^[1-9]\d*$/.test(publish) && /^[0-9a-f]{64}$/.test(digest), 'Require producer and publish run IDs and reviewed CI archive SHA256');
  assert(!fs.existsSync(output), 'Never overwrite a stage or the active package');
  const producerRunId = Number(ci), publishRunId = Number(publish);
  const release = await publishedRelease(version, producerRunId, publishRunId);
  const listing = await github('/actions/runs/' + ci + '/artifacts?per_page=100');
  const artifacts = listing.artifacts.filter(a => a.name === 'syntamark-' + release.sourceCommit);
  assert(artifacts.length === 1 && !artifacts[0].expired && artifacts[0].digest === 'sha256:' + digest, 'Reviewed CI artifact unavailable');
  const producerArtifactId = artifacts[0].id;
  const archive = await download(api + '/actions/artifacts/' + producerArtifactId + '/zip');
  const bytes = await download(nugetUrl(version));
  const manifest = {
    packageId: 'Syntamark', componentVersion: version, fileName: release.fileName, byteLength: bytes.length,
    sha256: sha(bytes), assemblySha256: assemblyHashes(zip(bytes)), sourceRepository: repository,
    sourceCommit: release.sourceCommit, producerRunId, producerArtifactId, producerArtifactSha256: digest, publishRunId,
    releaseSha256: release.releaseSha256
  };
  verifyFixedPackage(release.fileName, manifest, bytes, archive);
  fs.mkdirSync(path.dirname(output), { recursive: true });
  fs.mkdirSync(output);
  fs.mkdirSync(path.join(output, 'feed'));
  fs.writeFileSync(path.join(output, 'feed', release.fileName), bytes, { flag: 'wx' });
  fs.writeFileSync(path.join(output, 'publication-artifact.zip'), archive, { flag: 'wx' });
  fs.writeFileSync(path.join(output, 'component.json'), JSON.stringify(manifest, null, 2) + '\n', { flag: 'wx' });
  console.log(JSON.stringify({ state: 'STAGED_NOT_ACCEPTED', version, output }));
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const [action, ...args] = process.argv.slice(2);
  if (action === 'stage-published-stable' && args.length === 5) {
    await stage(...args);
  } else if (['verify-fixed', 'verify-fixed-package', 'verify-published-stable'].includes(action) && args.length === 1) {
    const manifest = json('component.json');
    const file = action === 'verify-fixed-package' ? args[0] : path.join(args[0], manifest.fileName);
    verifyFixedPackage(file, manifest);
    if (action === 'verify-published-stable') await verifyPublishedStable(manifest);
    console.log(JSON.stringify({ action, package: manifest.fileName, sha256: manifest.sha256, sourceCommit: manifest.sourceCommit }));
  } else {
    throw Error('Usage: Verify-FixedPackage.mjs verify-fixed <feed> | verify-fixed-package <nupkg> | stage-published-stable <version> <CI run ID> <publish run ID> <CI archive SHA256> <new stage> | verify-published-stable <feed>');
  }
}
