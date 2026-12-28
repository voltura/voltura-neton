import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const load = path => readFileSync(new URL('../' + path, import.meta.url), 'utf8');
const page = load('docs/index.html');
const script = load('docs/site.js');
const version = load('Voltura.NetOn.csproj').match(/<Version>(.*?)<\/Version>/)[1];
const base = 'https://github.com/voltura/voltura-neton/releases/download/';
const file = v => 'Voltura-NetOn-' + v + '-Setup-win-x64.exe';
const url = v => base + 'v' + v + '/' + file(v);
const release = v => ({
  tag_name: 'v' + v, draft: false, prerelease: false,
  assets: [{ name: file(v), state: 'uploaded', size: 101, browser_download_url: url(v) }]
});

async function check(response, expected = '1.0.13') {
  const links = Array.from({ length: 3 }, () => ({ href: url('1.0.13') }));
  await runInNewContext(script, {
    document: { querySelectorAll: selector => selector === 'a.download' ? links : [] },
    URL,
    fetch: async () => {
      if (response instanceof Error) throw response;
      return { ok: response !== 403, json: async () => response };
    }
  });
  assert.deepEqual(links.map(link => link.href), Array(3).fill(url(expected)));
}

test('all static links install the version built by the project without JavaScript', () => {
  const urls = [...page.matchAll(/<a class="[^"]*\bdownload\b[^"]*" href="([^"]+)"/g)].map(m => m[1]);
  assert.deepEqual(urls, Array(3).fill(url(version)));
});
test('new final releases work on every download button, including minor and major rollovers', async () => {
  for (const v of ['1.0.14', '1.0.100', '1.1.0', '2.0.0']) await check(release(v), v);
});
test('offline, unavailable and rate limited API keep the static installer', async () => {
  for (const res of [new Error('Offline'), 403, {}, null]) await check(res);
});
test('cached older releases cannot roll customers back', async () => {
  for (const v of ['1.0.9', '1.0.12', '0.99.99']) await check(release(v));
});
test('a renamed or older attached setup must agree with the release tag', async () => {
  const next = release('1.0.14');
  await check({ ...next, assets: release('1.0.11').assets });
  await check({ ...next, assets: [release('1.0.11').assets[0], ...next.assets] }, '1.0.14');
});
test('incomplete uploads must not replace a working installer', async () => {
  const next = release('1.0.14');
  await check({ ...next, assets: [{ ...next.assets[0], state: 'starter' }] });
  await check({ ...next, assets: [{ ...next.assets[0], size: 0 }] });
});
test('download URL must identify the precise expected repository, tag and x64 Setup asset', async () => {
  const next = release('1.0.14');
  for (const link of [url('1.0.15'), url('1.0.14').replace('x64', 'arm64'), url('1.0.14').replace('github.com', 'example.net')])
    await check({ ...next, assets: [{ ...next.assets[0], browser_download_url: link }] });
});
test('only stable, canonical versions are eligible', async () => {
  const next = release('1.0.14');
  for (const invalid of [{ ...next, draft: true }, { ...next, prerelease: true }, release('2..0'), release('1.1.0.0')])
    await check(invalid);
});
