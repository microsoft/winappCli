import { test, beforeEach, afterEach } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { run, timing } from './update-plugin-catalogs.mjs';

const SHA = '1111111111111111111111111111111111111111';
const BASE = '2222222222222222222222222222222222222222';
const json = data => JSON.stringify(data, null, 2) + '\n';
const source = path => ({ source: 'github', repo: 'microsoft/winappCli', path, ref: 'v0.8.0', sha: 'a'.repeat(40) });
const catalog = json({
  plugins: [
    { name: 'winui', version: '0.8.0', source: source('plugins/winui/agent-plugin') },
    { name: 'winappcli', version: '0.8.0', source: source('plugins/winapp') },
  ],
});
const changelog = '# Changelog\n\n## [Unreleased]\n\n### Changed\n\n- Something.\n';

let calls;
let routes;
let out;
const realFetch = globalThis.fetch;

// A tiny GitHub API: routes match `METHOD path` (query string included) by regex.
function serve(extraRoutes = []) {
  routes = [
    ...extraRoutes,
    ['GET', /^repos\/microsoft\/winappCli\/releases\/tags\/v0\.9\.0$/, () => ({ draft: false, prerelease: false })],
    ['GET', /^repos\/microsoft\/winappCli\/commits\/v0\.9\.0$/, () => ({ sha: SHA })],
    ['GET', /^repos\/microsoft\/winappCli\/contents\/.*plugin\.json\?ref=/, () => '{"version":"0.9.0"}'],
    ['GET', /^user$/, () => ({ login: 'catalog-bot' })],
    ['GET', /^repos\/microsoft\/win-dev-skills\/commits\/main$/, () => ({ sha: BASE })],
    ['GET', /^repos\/microsoft\/win-dev-skills\/contents\/CHANGELOG\.md\?ref=/, () => changelog],
    ['GET', /^repos\/microsoft\/win-dev-skills\/contents\/.*marketplace\.json\?ref=/, () => catalog],
    ['GET', /^repos\/microsoft\/win-dev-skills\/pulls\?state=open&head=/, () => []],
    ['GET', /^search\/issues\?/, () => ({ items: [] })],
    ['GET', /^repos\/catalog-bot\/win-dev-skills$/, () => ({ fork: true, parent: { full_name: 'microsoft/win-dev-skills' } })],
    ['POST', /^repos\/catalog-bot\/win-dev-skills\/merge-upstream$/, () => ({})],
    ['GET', /^repos\/catalog-bot\/win-dev-skills\/git\/commits\//, () => ({ tree: { sha: 'base-tree' } })],
    ['POST', /^repos\/catalog-bot\/win-dev-skills\/git\/trees$/, () => ({ sha: 'new-tree' })],
    ['POST', /^repos\/catalog-bot\/win-dev-skills\/git\/commits$/, () => ({ sha: 'new-commit' })],
    ['GET', /^repos\/catalog-bot\/win-dev-skills\/git\/ref\/heads\//, () => 404],
    ['POST', /^repos\/catalog-bot\/win-dev-skills\/git\/refs$/, () => ({})],
    ['POST', /^repos\/microsoft\/win-dev-skills\/pulls$/, () => ({ html_url: 'https://github.com/microsoft/win-dev-skills/pull/999' })],
  ];
}

beforeEach(() => {
  calls = [];
  out = mkdtempSync(join(tmpdir(), 'catalog-test-'));
  globalThis.fetch = async (url, init) => {
    const path = url.replace('https://api.github.com/', '');
    const call = { method: init.method, path, body: init.body && JSON.parse(init.body) };
    calls.push(call);
    const route = routes.find(([method, pattern]) => method === call.method && pattern.test(path));
    if (!route) throw new Error(`Unexpected request: ${call.method} ${path}`);
    const result = route[2](call);
    const status = typeof result === 'number' ? result : result?.status ?? 200;
    const text = typeof result === 'string' ? result : JSON.stringify(typeof result === 'number' ? { message: 'error' } : result ?? {});
    return { ok: status < 400, status, text: async () => text, json: async () => JSON.parse(text) };
  };
});

afterEach(() => {
  globalThis.fetch = realFetch;
  rmSync(out, { recursive: true, force: true });
});

const args = extra => ['--tag', 'v0.9.0', '--target', 'win-dev-skills', '--out', out, ...extra];
const env = { GH_TOKEN: 'token' };
const quiet = () => {};

test('opens one PR from the fork with every catalog and the changelog in one commit', async () => {
  serve();

  const [result] = await run(args([]), env, quiet);

  assert.equal(result.status, 'opened', result.reason);
  const tree = calls.find(c => c.path.endsWith('git/trees')).body;
  assert.equal(tree.base_tree, 'base-tree');
  assert.deepEqual(tree.tree.map(f => f.path), [
    '.github/plugin/marketplace.json', '.claude-plugin/marketplace.json', '.agents/plugins/marketplace.json', 'CHANGELOG.md',
  ]);
  assert.match(tree.tree[0].content, /"ref": "v0\.9\.0",\n\s+"sha": "1{40}"/);
  assert.deepEqual(calls.find(c => c.path.endsWith('git/commits') && c.method === 'POST').body.parents, [BASE]);
  assert.deepEqual(calls.find(c => c.path.endsWith('git/refs')).body, { ref: 'refs/heads/winappcli-catalog-v0.9.0', sha: 'new-commit' });
  const pr = calls.find(c => c.method === 'POST' && c.path === 'repos/microsoft/win-dev-skills/pulls').body;
  assert.equal(pr.head, 'catalog-bot:winappcli-catalog-v0.9.0');
  assert.equal(pr.base, 'main');
  assert.equal(pr.title, 'Pin winui and winappcli to microsoft/winappCli v0.9.0');
});

const openPr = (login, number) => ({
  user: { login }, head: { repo: { owner: { login } } }, html_url: `https://github.com/microsoft/win-dev-skills/pull/${number}`,
});

test("does nothing when the bot already has an open PR for this release", async () => {
  serve([['GET', /^repos\/microsoft\/win-dev-skills\/pulls\?state=open&head=catalog-bot%3Awinappcli-catalog-v0\.9\.0$/, () => [openPr('catalog-bot', 5)]]]);

  const [result] = await run(args([]), env, quiet);

  assert.equal(result.status, 'skipped');
  assert.match(result.reason, /pull\/5/);
  assert.deepEqual(calls.filter(c => c.method !== 'GET'), []);
});

test("someone else's open PR for the same release doesn't stop the update", async () => {
  serve([['GET', /^repos\/microsoft\/win-dev-skills\/pulls\?state=open/, () => [openPr('stranger', 6)]]]);

  const [result] = await run(args([]), env, quiet);

  assert.equal(result.status, 'opened', result.reason);
});

test('a dry run never writes to GitHub', async () => {
  serve();

  const [result] = await run(args(['--dry-run']), {}, quiet);

  assert.equal(result.status, 'would-open');
  assert.deepEqual(calls.filter(c => c.method !== 'GET'), []);
});

test('refuses a release whose plugin manifests declare another version', async () => {
  serve([['GET', /^repos\/microsoft\/winappCli\/contents\/plugins\/winui\//, () => '{"version":"0.8.5"}']]);

  await assert.rejects(run(args(['--dry-run']), {}, quiet), /declares version 0\.8\.5, not 0\.9\.0/);
});

test('waits for a new fork to have its main branch before syncing it', async () => {
  timing.pollMs = 0;
  let forkLookups = 0;
  let mainLookups = 0;
  serve([
    ['GET', /^repos\/catalog-bot\/win-dev-skills$/, () => (forkLookups++ === 0
      ? 404
      : { fork: true, parent: { full_name: 'microsoft/win-dev-skills' } })],
    ['POST', /^repos\/microsoft\/win-dev-skills\/forks$/, () => ({})],
    // The repository exists before its git data has been copied.
    ['GET', /^repos\/catalog-bot\/win-dev-skills\/git\/ref\/heads\/main$/, () => (mainLookups++ < 2 ? 409 : { object: { sha: BASE } })],
  ]);

  const [result] = await run(args([]), env, quiet);

  assert.equal(result.status, 'opened', result.reason);
  const paths = calls.map(c => `${c.method} ${c.path}`);
  assert.ok(paths.indexOf('POST repos/catalog-bot/win-dev-skills/merge-upstream') > paths.lastIndexOf('GET repos/catalog-bot/win-dev-skills/git/ref/heads/main'));
  assert.equal(mainLookups, 3);
});
test('names the missing workflow scope when syncing the fork is refused', async () => {
  serve([
    ['POST', /^repos\/catalog-bot\/win-dev-skills\/merge-upstream$/, () => ({
      status: 422,
      message: 'refusing to allow a Personal Access Token to create or update workflow `.github/workflows/stale.yml` without `workflow` scope',
    })],
  ]);

  const [result] = await run(args([]), env, quiet);

  assert.equal(result.status, 'failed');
  assert.match(result.reason, /needs the workflow scope as well as public_repo/);
  assert.doesNotMatch(result.reason, /Reset the fork/);
});
