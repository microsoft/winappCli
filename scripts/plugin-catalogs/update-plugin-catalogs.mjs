#!/usr/bin/env node
// Opens PRs that pin the winui and winappcli plugins to a microsoft/winappCli release in
// microsoft/win-dev-skills and github/awesome-copilot. Run by
// .github/workflows/update-plugin-catalogs.yml; see .pipelines/README.md for setup.
//
//   node scripts/plugin-catalogs/update-plugin-catalogs.mjs --tag v0.8.0 --dry-run
//
// Options:
//   --tag <vX.Y.Z>             Release to pin (required).
//   --dry-run                  Print the edits and PR bodies; never write to GitHub.
//   --target <name>            all (default), win-dev-skills, or awesome-copilot.
//   --base-ref <target>=<ref>  Dry run only: edit the catalogs as of <ref> instead of main.
//   --out <dir>                Where to write before/after files and PR bodies.
//
// Reads GH_TOKEN (or GITHUB_TOKEN). A real run needs a classic token with the public_repo and
// workflow scopes from the account that owns the forks the PRs come from.

import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync, appendFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import {
  SOURCE_REPO, TARGETS, parseReleaseTag, pinCatalog, addChangelogEntry, renderPr,
} from './catalog-edits.mjs';

const API = 'https://api.github.com';

function parseArgs(argv) {
  const args = { target: 'all', baseRefs: {}, dryRun: false };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    const value = () => {
      if (i + 1 >= argv.length) throw new Error(`${arg} needs a value.`);
      return argv[++i];
    };
    if (arg === '--tag') args.tag = value();
    else if (arg === '--dry-run') args.dryRun = true;
    else if (arg === '--target') args.target = value();
    else if (arg === '--out') args.out = value();
    else if (arg === '--base-ref') {
      const [target, ref] = value().split('=');
      if (!TARGETS[target] || !ref) throw new Error('--base-ref expects <target>=<ref>, for example win-dev-skills=main.');
      args.baseRefs[target] = ref;
    } else throw new Error(`Unknown option '${arg}'.`);
  }
  if (!args.tag) throw new Error('--tag is required, for example --tag v0.8.0.');
  if (args.target !== 'all' && !TARGETS[args.target]) {
    throw new Error(`--target must be all, ${Object.keys(TARGETS).join(', or ')}.`);
  }
  if (!args.dryRun && Object.keys(args.baseRefs).length) {
    throw new Error('--base-ref only works with --dry-run. Real PRs always start from main.');
  }
  return args;
}

function createClient({ token, dryRun }) {
  return async function gh(method, path, { body, raw, allow404 } = {}) {
    if (dryRun && method !== 'GET') throw new Error(`Dry run tried to ${method} ${path}.`);
    const headers = {
      Accept: raw ? 'application/vnd.github.raw+json' : 'application/vnd.github+json',
      'X-GitHub-Api-Version': '2022-11-28',
      'User-Agent': 'winappcli-plugin-catalogs',
    };
    if (token) headers.Authorization = `Bearer ${token}`;
    if (body) headers['Content-Type'] = 'application/json';
    const response = await fetch(`${API}/${path}`, { method, headers, body: body && JSON.stringify(body) });
    if (allow404 && response.status === 404) return undefined;
    if (!response.ok) {
      throw new Error(`${method} ${path} failed: ${response.status} ${(await response.text()).slice(0, 500)}`);
    }
    if (response.status === 204) return undefined;
    return raw ? response.text() : response.json();
  };
}

const encodePath = path => path.split('/').map(encodeURIComponent).join('/');
const readFile = (gh, repo, path, ref) =>
  gh('GET', `repos/${repo}/contents/${encodePath(path)}?ref=${encodeURIComponent(ref)}`, { raw: true });

async function resolvePin(gh, tag) {
  const { version } = parseReleaseTag(tag);
  const release = await gh('GET', `repos/${SOURCE_REPO}/releases/tags/${tag}`, { allow404: true });
  if (!release) throw new Error(`No published GitHub release for ${tag} in ${SOURCE_REPO}.`);
  if (release.draft || release.prerelease) {
    throw new Error(`${tag} is a ${release.draft ? 'draft' : 'prerelease'}. Catalogs pin full releases only; run this again after the release is published as a full release.`);
  }
  const { sha } = await gh('GET', `repos/${SOURCE_REPO}/commits/${tag}`);

  // The catalogs' own CI rejects a pin whose version differs from the plugin manifest at that
  // commit, so catch it here, before opening two PRs that can't merge.
  for (const manifest of ['plugins/winapp/plugin.json', 'plugins/winui/agent-plugin/plugin.json']) {
    const declared = JSON.parse(await readFile(gh, SOURCE_REPO, manifest, sha)).version;
    if (declared !== version) {
      throw new Error(`${manifest} at ${tag} declares version ${declared}, not ${version}. Fix the manifest version before pinning this release.`);
    }
  }
  return { tag, version, sha, releaseUrl: `https://github.com/${SOURCE_REPO}/releases/tag/${tag}` };
}

// Any open PR that already moves these listings to this tag, whoever opened it. Our own PR is
// found by its branch; a hand-made one (like microsoft/win-dev-skills#219) by its title.
async function findOpenPr(gh, repo, pin, head) {
  if (head) {
    const [owner] = head.split(':');
    const prs = await gh('GET', `repos/${repo}/pulls?state=open&head=${encodeURIComponent(head)}`);
    const own = prs.find(pr => pr.head.repo?.owner?.login?.toLowerCase() === owner.toLowerCase());
    if (own) return own.html_url;
  }
  const query = encodeURIComponent(`repo:${repo} is:pr is:open in:title "${pin.tag}"`);
  const { items } = await gh('GET', `search/issues?q=${query}&per_page=50`);
  const match = items.find(pr => /\bwinui\b/i.test(pr.title) && /\bwinappcli\b/i.test(pr.title) && pr.title.includes(pin.tag));
  return match?.html_url;
}

export const timing = { pollMs: 5000, attempts: 24 };

// GitHub creates forks asynchronously: the repository can exist before its main branch does,
// and git endpoints can answer 409 while the data is still being copied.
async function waitForFork(gh, fork) {
  let lastError;
  for (let attempt = 0; attempt < timing.attempts; attempt++) {
    try {
      const repo = await gh('GET', `repos/${fork}`, { allow404: true });
      if (repo && await gh('GET', `repos/${fork}/git/ref/heads/main`, { allow404: true })) return repo;
    } catch (error) {
      lastError = error;
    }
    await new Promise(resolve => setTimeout(resolve, timing.pollMs));
  }
  throw new Error(`Fork ${fork} was not ready within ${(timing.attempts * timing.pollMs) / 1000} seconds. Rerun the workflow.${lastError ? ` ${lastError.message}` : ''}`);
}

// Returns `<login>/<repo>`, forking if needed. Syncing main puts the upstream commit the PR
// branch starts from into the fork; the fork's own main is never used.
async function prepareFork(gh, upstream, login) {
  const name = upstream.split('/')[1];
  const fork = `${login}/${name}`;
  let repo = await gh('GET', `repos/${fork}`, { allow404: true });
  if (!repo) {
    console.log(`Creating fork ${fork}...`);
    await gh('POST', `repos/${upstream}/forks`, { body: { default_branch_only: true } });
    repo = await waitForFork(gh, fork);
  }
  if (!repo.fork || repo.parent?.full_name?.toLowerCase() !== upstream.toLowerCase()) {
    throw new Error(`${fork} exists but is not a fork of ${upstream}. Rename it so the token's account can fork ${upstream}.`);
  }
  try {
    await gh('POST', `repos/${fork}/merge-upstream`, { body: { branch: 'main' } });
  } catch (error) {
    const fix = /workflow` scope/.test(error.message)
      ? "Upstream changed a workflow file, so PLUGIN_CATALOG_PR_TOKEN needs the workflow scope as well as public_repo. Replace the secret, then rerun."
      : "Reset the fork's main to upstream, then rerun.";
    throw new Error(`Could not sync ${fork} main with ${upstream}. ${fix} ${error.message}`);
  }
  return fork;
}

async function pushBranch(gh, fork, branch, baseSha, files, message) {
  const base = await gh('GET', `repos/${fork}/git/commits/${baseSha}`);
  const tree = await gh('POST', `repos/${fork}/git/trees`, {
    body: {
      base_tree: base.tree.sha,
      tree: files.map(f => ({ path: f.path, mode: '100644', type: 'blob', content: f.after })),
    },
  });
  const commit = await gh('POST', `repos/${fork}/git/commits`, {
    body: { message, tree: tree.sha, parents: [baseSha] },
  });
  const existing = await gh('GET', `repos/${fork}/git/ref/heads/${branch}`, { allow404: true });
  if (existing) {
    // No open PR uses this branch (checked before), so it is a leftover from an earlier run.
    await gh('PATCH', `repos/${fork}/git/refs/heads/${branch}`, { body: { sha: commit.sha, force: true } });
  } else {
    await gh('POST', `repos/${fork}/git/refs`, { body: { ref: `refs/heads/${branch}`, sha: commit.sha } });
  }
}

function writeOutputs(dir, files, pr) {
  for (const f of files) {
    for (const side of ['before', 'after']) {
      const path = join(dir, side, f.path);
      mkdirSync(dirname(path), { recursive: true });
      writeFileSync(path, f[side]);
    }
  }
  writeFileSync(join(dir, 'pr-title.txt'), pr.title + '\n');
  writeFileSync(join(dir, 'pr-body.md'), pr.body);
}

function diff(dir) {
  try {
    execFileSync('git', ['-c', 'core.autocrlf=false', '-c', 'core.safecrlf=false', 'diff', '--no-index', '--no-color', '--no-prefix', 'before', 'after'], { cwd: dir, encoding: 'utf8' });
    return '';
  } catch (error) {
    // git diff exits 1 when the trees differ.
    if (error.status === 1) return error.stdout;
    return '(git is not available to show a diff)';
  }
}

async function updateTarget(gh, name, pin, options) {
  const target = TARGETS[name];
  const branch = `winappcli-catalog-${pin.tag}`;
  const login = options.dryRun ? undefined : options.login;

  const baseRef = options.baseRefs[name] ?? 'main';
  const { sha: baseSha } = await gh('GET', `repos/${target.repo}/commits/${encodeURIComponent(baseRef)}`);

  const files = [];
  const edits = [];
  const newerPins = [];
  for (const catalog of target.catalogs) {
    const before = await readFile(gh, target.repo, catalog.path, baseSha);
    const result = pinCatalog(before, catalog.path, pin);
    for (const [plugin, version] of Object.entries(result.newerPins)) newerPins.push(`${plugin} ${version} in ${catalog.path}`);
    edits.push({ label: catalog.label, changes: result.changes });
    if (result.text !== before) files.push({ path: catalog.path, before, after: result.text });
  }

  const summary = { name, repo: target.repo, base: `${baseRef} (${baseSha.slice(0, 7)})` };
  if (newerPins.length) {
    return { ...summary, status: 'skipped', reason: `already pins a newer release: ${newerPins.join('; ')}` };
  }
  if (!files.length) return { ...summary, status: 'skipped', reason: `already pinned to ${pin.tag}` };

  if (target.changelog) {
    const before = await readFile(gh, target.repo, target.changelog, baseSha);
    const after = addChangelogEntry(before, pin);
    if (after !== before) files.push({ path: target.changelog, before, after });
  }

  const pr = renderPr(name, {
    pin, edits: edits.filter(e => Object.keys(e.changes).length), branch,
    forkOwner: login ?? '<fork-owner>', runUrl: options.runUrl,
  });
  const dir = join(options.out, name);
  writeOutputs(dir, files, pr);
  const result = { ...summary, files: files.map(f => f.path), title: pr.title, body: pr.body, diff: diff(dir), dir };

  const existing = await findOpenPr(gh, target.repo, pin, login && `${login}:${branch}`);
  if (existing) return { ...result, status: 'skipped', reason: `an open PR already does this: ${existing}` };
  if (options.dryRun) return { ...result, status: 'would-open' };

  const fork = await prepareFork(gh, target.repo, login);
  await pushBranch(gh, fork, branch, baseSha, files, pr.title);
  const created = await gh('POST', `repos/${target.repo}/pulls`, {
    body: { title: pr.title, head: `${login}:${branch}`, base: 'main', body: pr.body, maintainer_can_modify: true },
  });
  return { ...result, status: 'opened', url: created.html_url };
}

function report(results, pin, dryRun) {
  const lines = [`## Plugin catalogs → ${pin.tag}${dryRun ? ' (dry run)' : ''}`, ''];
  lines.push(`Pin: \`${pin.tag}\` → \`${pin.sha}\`, version \`${pin.version}\``, '');
  for (const r of results) {
    const status = {
      opened: `opened ${r.url}`,
      'would-open': 'would open a PR',
      skipped: `skipped: ${r.reason}`,
      failed: `failed: ${r.reason}`,
    }[r.status];
    lines.push(`- **${r.repo}** (from ${r.base}): ${status}`);
  }
  for (const r of results.filter(x => x.title)) {
    lines.push('', `<details><summary>${r.repo}: ${r.title}</summary>`, '', '```diff', r.diff.trimEnd(), '```', '', r.body, '</details>');
  }
  return lines.join('\n') + '\n';
}

// Returns one result per catalog repo. Exported so the tests can run it against a mocked API.
export async function run(argv, env = process.env, log = console.log) {
  const args = parseArgs(argv);
  const token = env.GH_TOKEN || env.GITHUB_TOKEN;
  if (!args.dryRun && !token) throw new Error('Set GH_TOKEN to a token that can push to the forks and open PRs (see .pipelines/README.md).');
  const gh = createClient({ token, dryRun: args.dryRun });

  const pin = await resolvePin(gh, args.tag);
  const options = {
    dryRun: args.dryRun,
    baseRefs: args.baseRefs,
    out: args.out ?? join(tmpdir(), `plugin-catalogs-${args.tag}`),
    runUrl: env.GITHUB_RUN_ID
      ? `${env.GITHUB_SERVER_URL}/${env.GITHUB_REPOSITORY}/actions/runs/${env.GITHUB_RUN_ID}`
      : undefined,
  };
  if (!args.dryRun) options.login = (await gh('GET', 'user')).login;

  const names = args.target === 'all' ? Object.keys(TARGETS) : [args.target];
  const results = [];
  for (const name of names) {
    try {
      results.push(await updateTarget(gh, name, pin, options));
    } catch (error) {
      results.push({ name, repo: TARGETS[name].repo, base: args.baseRefs[name] ?? 'main', status: 'failed', reason: error.message });
    }
  }

  const text = report(results, pin, args.dryRun);
  log(text);
  log(`Files written to ${options.out}`);
  if (env.GITHUB_STEP_SUMMARY) appendFileSync(env.GITHUB_STEP_SUMMARY, text);
  return results;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  run(process.argv.slice(2))
    .then(results => { if (results.some(r => r.status === 'failed')) process.exitCode = 1; })
    .catch(error => {
      console.error(`error: ${error.message}`);
      // Failures before the per-catalog report (bad tag, expired token) also go to the run page.
      if (process.env.GITHUB_ACTIONS) {
        console.log(`::error::${error.message}`);
        if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, `## Plugin catalogs: failed\n\n${error.message}\n`);
      }
      process.exitCode = 1;
    });
}
