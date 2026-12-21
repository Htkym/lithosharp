import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { verifyFixedPackage, verifyPublishedStable } from './Verify-FixedPackage.mjs';

const directory = path.dirname(fileURLToPath(import.meta.url));
const manifest = JSON.parse(fs.readFileSync(path.join(directory, 'component.json')));
const file = path.join(directory, 'feed', manifest.fileName);
const bytes = fs.readFileSync(file);
const changed = '0'.repeat(64);

test('the signed package and the archived CI package have the same payload and repository identity', () => {
  verifyFixedPackage(file);
  assert.throws(() => verifyFixedPackage(file, { ...manifest, sourceCommit: '0'.repeat(40) }), /repository metadata/);
  assert.throws(() => verifyFixedPackage(file, { ...manifest, sha256: changed }), /NuGet archive bytes/);
  assert.throws(() => verifyFixedPackage(file, { ...manifest, producerArtifactSha256: changed }), /Producer archive bytes/);
  assert.throws(() => verifyFixedPackage(file, { ...manifest, releaseSha256: changed }), /GitHub release/);
});

test('every runtime and compiler assembly must match the selected archive', () => {
  for (const framework of ['net10.0', 'net11.0', 'netstandard2.0']) {
    const altered = structuredClone(manifest);
    altered.assemblySha256[framework] = changed;
    assert.throws(() => verifyFixedPackage(file, altered), /assembly hashes/);
    delete altered.assemblySha256[framework];
    assert.throws(() => verifyFixedPackage(file, altered), /assembly hashes/);
  }
});

test('recording a replacement archive under the same name cannot bypass the CI payload check', () => {
  const replacement = Buffer.from(bytes);
  for (const offset of [bytes.indexOf('README.md'), bytes.lastIndexOf('README.md')]) {
    replacement.write('README.en', offset);
  }
  const sha256 = createHash('sha256').update(replacement).digest('hex');
  assert.throws(() => verifyFixedPackage(file, { ...manifest, byteLength: replacement.length, sha256 }, replacement),
    /NuGet package differs from CI at README.md/);
});

test('staging rejects preview versions and existing destinations before fetching or writing', () => {
  for (const [version, reason] of [[manifest.componentVersion + '-preview.1', /exact stable/], [manifest.componentVersion, /Never overwrite/]]) {
    const result = spawnSync(process.execPath, [path.join(directory, 'Verify-FixedPackage.mjs'), 'stage-published-stable',
      version, '1', '2', changed, directory], { encoding: 'utf8', windowsHide: true });
    assert.notEqual(result.status, 0);
    assert.match(result.stderr, reason);
  }
});

test('stable verification binds the release and both workflows to the tag without re-downloading a CI artifact', async t => {
  const tag = 'v' + manifest.componentVersion;
  const run = { head_sha: manifest.sourceCommit, status: 'completed', conclusion: 'success' };
  const ci = { ...run, id: manifest.producerRunId, head_branch: 'main', event: 'push', path: '.github/workflows/component.yml' };
  const publish = { ...run, id: manifest.publishRunId, head_branch: tag, event: 'workflow_dispatch', path: '.github/workflows/publish-nuget.yml' };
  const asset = { name: manifest.fileName, digest: 'sha256:' + manifest.releaseSha256 };
  const responses = new Map([
    ['/git/ref/tags/' + tag, { ref: 'refs/tags/' + tag, object: { type: 'commit', sha: manifest.sourceCommit } }],
    ['/releases/tags/' + tag, { tag_name: tag, draft: false, prerelease: false, assets: [asset] }],
    ['/actions/runs/' + ci.id, ci],
    ['/actions/runs/' + publish.id, publish]
  ]);
  t.mock.method(globalThis, 'fetch', async url => {
    if (new URL(url).hostname === 'api.nuget.org') return new Response(bytes);
    const data = responses.get(url.replace('https://api.github.com/repos/Htkym/syntamark', ''));
    assert.ok(data, 'Unexpected release dependency: ' + url);
    return Response.json(data);
  });
  await verifyPublishedStable(manifest);
  ci.event = 'pull_request';
  await assert.rejects(verifyPublishedStable(manifest), /component\.yml/);
  ci.event = 'push';
  publish.head_sha = '0'.repeat(40);
  await assert.rejects(verifyPublishedStable(manifest), /publish-nuget\.yml/);
  publish.head_sha = manifest.sourceCommit;
  asset.digest = 'sha256:' + changed;
  await assert.rejects(verifyPublishedStable(manifest), /GitHub release differs/);
});
