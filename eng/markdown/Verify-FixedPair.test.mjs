import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {spawnSync} from 'node:child_process';
import test from 'node:test';
import {checkPublishedPayload,publicationAccept,verifyFixedPackage,verifyPublicationReceipt} from './Verify-FixedPair.mjs';

const directory=path.dirname(fileURLToPath(import.meta.url));
const pair=JSON.parse(fs.readFileSync(path.join(directory,'component-pair.json')));
const feed=path.join(directory,'feed');
const packagePath=kind=>path.join(feed,pair.artifacts[kind].fileName);

test('the selected archives retain their exact metadata and Source identity',()=>{
  for(const kind of ['runtime','source'])assert.equal(verifyFixedPackage(packagePath(kind)).kind,kind);
});

test('the runtime verifier binds every framework DLL to the selected pair',()=>{
  for(const framework of ['net10.0','net11.0']){
    const tampered=structuredClone(pair);
    tampered.artifacts.runtime.assemblySha256[framework]='0'.repeat(64);
    assert.throws(()=>verifyFixedPackage(packagePath('runtime'),tampered),/Fixed runtime DLL mismatch/);
    delete tampered.artifacts.runtime.assemblySha256[framework];
    assert.throws(()=>verifyFixedPackage(packagePath('runtime'),tampered),/Fixed runtime DLL set differs/);
  }
});

test('historical single-DLL manifests remain verifiable',()=>{
  for(const version of fs.readdirSync(path.join(directory,'history'))){
    const historical=JSON.parse(fs.readFileSync(path.join(directory,'history',version,'component-pair.json')));
    for(const kind of ['runtime','source']){
      const archive=path.join(feed,historical.artifacts[kind].fileName);
      assert.equal(verifyFixedPackage(archive,historical).kind,kind);
    }
  }
});

test('a preview archive cannot become stable by renaming the selection',()=>{
  const preview=JSON.parse(fs.readFileSync(path.join(directory,'history/2.0.0-preview.2026111303/component-pair.json')));
  const renamed=structuredClone(preview);renamed.componentVersion='2.0.0';
  for(const a of Object.values(renamed.artifacts)){
    a.componentVersion=renamed.componentVersion;a.fileName=a.packageId+'.'+renamed.componentVersion+'.nupkg';
  }
  const archive=fs.readFileSync(path.join(feed,preview.artifacts.runtime.fileName));
  assert.throws(()=>verifyFixedPackage(renamed.artifacts.runtime.fileName,renamed,archive),/source\/contract manifest differs/);
});

test('missing or historical provenance cannot qualify the new stable pair',()=>{
  const temporary=fs.mkdtempSync(path.join(os.tmpdir(),'published-pair-guard-'));
  try {
    assert.throws(()=>verifyPublicationReceipt(pair,feed,temporary),/requires observed publication provenance/);
    fs.copyFileSync(path.join(directory,'history/2.0.0/release-provenance.json'),path.join(temporary,'release-provenance.json'));
    assert.throws(()=>verifyPublicationReceipt(pair,feed,temporary),/provenance differs/);
  } finally {
    fs.rmSync(temporary,{recursive:true});
  }
});

test('publication comparison rejects different package payloads',()=>{
  const runtime=fs.readFileSync(packagePath('runtime'));
  checkPublishedPayload(runtime,runtime);
  assert.throws(()=>checkPublishedPayload(runtime,fs.readFileSync(packagePath('source'))),/differs from the sealed pair/);
});

test('stable staging refuses preview input before any download or write',()=>{
  const output=path.join(os.tmpdir(),'unissued-stable-'+process.pid);
  const result=spawnSync(process.execPath,[path.join(directory,'Verify-FixedPair.mjs'),'stage-published-stable','2.0.0-preview.1','1','0'.repeat(64),output],{encoding:'utf8',windowsHide:true});
  assert.notEqual(result.status,0);assert.match(result.stderr,/Require the exact stable Syntamark target/);
  assert.equal(fs.existsSync(output),false);
});

test('GitHub artifact downloads use the API media type before the ZIP redirect',()=>{
  assert.equal(publicationAccept('https://api.github.com/repos/Htkym/syntamark/actions/artifacts/123/zip',true),'application/vnd.github+json');
  assert.equal(publicationAccept('https://api.github.com/repos/Htkym/syntamark/actions/runs/123'),'application/vnd.github+json');
  assert.equal(publicationAccept('https://api.nuget.org/v3-flatcontainer/syntamark/2.0.0/syntamark.2.0.0.nupkg',true),'application/octet-stream');
});
