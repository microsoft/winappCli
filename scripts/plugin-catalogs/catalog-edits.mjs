// Pure edits for the plugin catalogs that list winui and winappcli. No network access, so the
// unit tests in catalog-edits.test.mjs cover every byte this automation writes.

export const SOURCE_REPO = 'microsoft/winappCli';
export const PLUGINS = ['winui', 'winappcli'];

export const TARGETS = {
  'win-dev-skills': {
    repo: 'microsoft/win-dev-skills',
    catalogs: [
      { path: '.github/plugin/marketplace.json', label: 'Copilot' },
      { path: '.claude-plugin/marketplace.json', label: 'Claude' },
      { path: '.agents/plugins/marketplace.json', label: 'Codex' },
    ],
    changelog: 'CHANGELOG.md',
  },
  'awesome-copilot': {
    repo: 'github/awesome-copilot',
    catalogs: [
      { path: 'plugins/external.json', label: '`plugins/external.json`' },
      { path: '.github/plugin/marketplace.json', label: 'its `.github/plugin/marketplace.json` mirror' },
    ],
  },
};

const STABLE_TAG = /^v(\d+)\.(\d+)\.(\d+)$/;

// Catalogs pin full releases only. A tag with a SemVer prerelease suffix (v1.0.0-preview.1) is
// never pinned; the caller separately rejects GitHub releases marked as prereleases.
export function parseReleaseTag(tag) {
  const match = STABLE_TAG.exec(tag ?? '');
  if (!match) {
    throw new Error(`'${tag}' is not a release tag. Catalogs pin full releases only, tagged vMAJOR.MINOR.PATCH (for example v0.8.0).`);
  }
  return { tag, version: `${match[1]}.${match[2]}.${match[3]}` };
}

export function compareVersions(a, b) {
  const pa = a.split('.').map(Number);
  const pb = b.split('.').map(Number);
  for (let i = 0; i < 3; i++) {
    if (pa[i] !== pb[i]) return pa[i] < pb[i] ? -1 : 1;
  }
  return 0;
}

function pinnedVersion(entry) {
  const candidate = entry.version ?? entry.source?.ref?.replace(/^v/, '');
  return candidate && /^\d+\.\d+\.\d+$/.test(candidate) ? candidate : undefined;
}

function assertSourceRepo(entry, catalogPath) {
  const source = entry.source ?? {};
  const repo = source.source === 'github'
    ? source.repo
    : source.source === 'git-subdir'
      ? source.url?.replace(/^https:\/\/github\.com\//i, '').replace(/\.git$/i, '')
      : undefined;
  if (repo?.toLowerCase() !== SOURCE_REPO.toLowerCase()) {
    throw new Error(`${catalogPath}: '${entry.name}' installs from '${repo ?? source.source}', not ${SOURCE_REPO}. Update this listing by hand.`);
  }
}

// Returns the entry pinned to the release, keeping key order stable: a missing `ref` goes right
// before `sha`, which is where the catalog maintainers put it by hand.
export function pinEntry(entry, pin) {
  const changes = [];
  const next = {};
  for (const [key, value] of Object.entries(entry)) {
    if (key === 'version' && value !== pin.version) {
      changes.push({ field: 'version', from: value, to: pin.version });
      next.version = pin.version;
    } else if (key === 'source') {
      next.source = pinSource(value, pin, changes);
    } else {
      next[key] = value;
    }
  }
  return { entry: next, changes };
}

function pinSource(source, pin, changes) {
  const next = {};
  const set = (field, to) => {
    if (source[field] !== to) changes.push({ field: `source.${field}`, from: source[field], to });
    next[field] = to;
  };
  for (const [key, value] of Object.entries(source)) {
    if (key === 'sha' && !('ref' in source)) set('ref', pin.tag);
    if (key === 'ref' || key === 'sha') set(key, key === 'ref' ? pin.tag : pin.sha);
    else next[key] = value;
  }
  if (!('ref' in next)) set('ref', pin.tag);
  if (!('sha' in next)) set('sha', pin.sha);
  return next;
}

// Edits one catalog file. Throws rather than writing something a reviewer would have to untangle:
// a missing plugin, a listing from another repo, or a file whose formatting would not round-trip.
export function pinCatalog(text, catalogPath, pin) {
  const data = JSON.parse(text);
  if (JSON.stringify(data, null, 2) + '\n' !== text) {
    throw new Error(`${catalogPath}: formatting is not 2-space JSON with a trailing newline, so an automated edit would rewrite unrelated lines. Update it by hand.`);
  }
  const list = Array.isArray(data) ? data : data.plugins;
  if (!Array.isArray(list)) throw new Error(`${catalogPath}: no plugin list found.`);

  const result = { changes: {}, newerPins: {} };
  for (const name of PLUGINS) {
    const index = list.findIndex(p => p.name === name);
    if (index < 0) throw new Error(`${catalogPath}: no '${name}' entry.`);
    assertSourceRepo(list[index], catalogPath);
    const current = pinnedVersion(list[index]);
    if (current && compareVersions(current, pin.version) > 0) {
      result.newerPins[name] = current;
      continue;
    }
    const { entry, changes } = pinEntry(list[index], pin);
    list[index] = entry;
    if (changes.length) result.changes[name] = changes;
  }
  result.text = JSON.stringify(data, null, 2) + '\n';
  return result;
}

export function changelogBullet(pin) {
  return `- **\`winui\` and \`winappcli\` plugins** move to WinApp CLI ${pin.version}, pinned to\n` +
    `  microsoft/winappCli \`${pin.tag}\` ([release notes](${pin.releaseUrl})).\n`;
}

// Adds a bullet under `## [Unreleased]` → `### Changed`, creating that subsection if needed.
// Returns the text unchanged when the Unreleased section already mentions this pin.
export function addChangelogEntry(text, pin) {
  const eol = text.includes('\r\n') ? '\r\n' : '\n';
  const lines = text.split(/\r?\n/);
  const start = lines.findIndex(l => /^## \[Unreleased\]/i.test(l));
  if (start < 0) throw new Error('CHANGELOG.md: no `## [Unreleased]` section.');
  let end = lines.findIndex((l, i) => i > start && /^## /.test(l));
  if (end < 0) end = lines.length;

  if (lines.slice(start, end).some(l => l.includes(`microsoft/winappCli \`${pin.tag}\``))) {
    return text;
  }

  const bullet = changelogBullet(pin).trimEnd().split('\n');
  const changed = lines.findIndex((l, i) => i > start && i < end && /^### Changed\s*$/.test(l));
  let insertAt;
  let insert;
  if (changed >= 0) {
    insertAt = changed + 1;
    while (insertAt < end && lines[insertAt].trim() === '') insertAt++;
    insert = [...bullet];
    if (insertAt >= end || lines[insertAt].startsWith('#')) insert.push('');
  } else {
    // Keep a Changelog order: Added, Changed, then everything else.
    const later = lines.findIndex((l, i) => i > start && i < end && /^### /.test(l) && !/^### Added\s*$/.test(l));
    insertAt = later >= 0 ? later : end;
    while (insertAt > start + 1 && lines[insertAt - 1].trim() === '') insertAt--;
    insert = ['', '### Changed', '', ...bullet];
    if (insertAt < lines.length && lines[insertAt].trim() !== '') insert.push('');
  }
  lines.splice(insertAt, 0, ...insert);
  return lines.join(eol);
}

const short = sha => sha.slice(0, 7);

function describeChange(change, pin) {
  const fmt = (field, value) => field === 'source.sha' ? `\`${short(value)}\`` : `\`${value}\``;
  const to = change.field === 'source.sha'
    ? `[\`${short(change.to)}\`](https://github.com/${SOURCE_REPO}/commit/${change.to}) (the commit the \`${pin.tag}\` tag points at)`
    : fmt(change.field, change.to);
  return change.from === undefined
    ? `adds \`${change.field}\` ${to}`
    : `\`${change.field}\` ${fmt(change.field, change.from)} → ${to}`;
}

function joinLabels(labels) {
  if (labels.length <= 2) return labels.join(' and ');
  return `${labels.slice(0, -1).join(', ')}, and ${labels.at(-1)}`;
}

// One bullet per plugin and distinct set of changes, naming the catalogs it applies to when the
// catalogs differ.
export function describeEdits(edits, pin, { catalogNoun = '' } = {}) {
  const bullets = [];
  for (const name of PLUGINS) {
    const groups = new Map();
    for (const edit of edits) {
      const changes = edit.changes[name];
      if (!changes) continue;
      const text = changes.map(c => describeChange(c, pin)).join(', ');
      if (!groups.has(text)) groups.set(text, []);
      groups.get(text).push(edit.label);
    }
    for (const [text, labels] of groups) {
      const noun = catalogNoun ? ` ${catalogNoun}${labels.length > 1 ? 's' : ''}` : '';
      const where = labels.length === edits.length ? '' : ` (${joinLabels(labels)}${noun})`;
      bullets.push(`- \`${name}\`${where}: ${text}.`);
    }
  }
  return bullets.join('\n');
}

export function renderPr(targetName, { pin, edits, branch, forkOwner, runUrl }) {
  const automation = runUrl
    ? `Opened by microsoft/winappCli's [\`Update plugin catalogs\` workflow](${runUrl}) when ${pin.tag} was released.`
    : `Opened by microsoft/winappCli's \`Update plugin catalogs\` workflow when ${pin.tag} was released.`;

  if (targetName === 'win-dev-skills') {
    return {
      title: `Pin winui and winappcli to microsoft/winappCli ${pin.tag}`,
      body: `<!--
Changing winui or winappcli skills, agents, or manifests? Open the PR in microsoft/winappCli
instead: https://github.com/microsoft/winappCli
This repo holds the plugin catalog. See CONTRIBUTING.md.
-->

## Description

Moves \`winui\` and \`winappcli\` to the [microsoft/winappCli \`${pin.tag}\`](${pin.releaseUrl}) release in all three catalogs. Anyone who adds this marketplace gets both plugins at ${pin.version}.

${describeEdits(edits, pin, { catalogNoun: 'catalog' })}

What changes for users: see the [${pin.tag} release notes](${pin.releaseUrl}).

## Related Issue

Related to the microsoft/winappCli [${pin.tag} release](${pin.releaseUrl}).

## Type of Change

- 📦 Catalog entry added, moved to a new pin, or removed

## Checklist

- [x] All three catalogs (\`.github/plugin\`, \`.claude-plugin\`, \`.agents/plugins\`) list the same plugins at the same pin
- [ ] Installed the plugin from this branch on each host and confirmed its skills load
- [x] If user-facing: added a bullet to \`## [Unreleased]\` in \`CHANGELOG.md\`

## Additional Notes

- ${automation}
- This PR doesn't bump the catalog version or add a dated CHANGELOG section. The catalog maintainers pick when to release (RELEASING.md). If \`## [Unreleased]\` already describes an older pin of these plugins, fold it into the new bullet.
- Before merging, install from this branch on each host, for example \`copilot plugin marketplace add ${forkOwner}/win-dev-skills#${branch}\`, and confirm the skills load.

## AI Description

<!-- ai-description-start -->
_This section is auto-generated by AI when the PR is opened or updated. To opt out, delete this entire section including the marker comments._
<!-- ai-description-end -->
`,
    };
  }

  return {
    title: `Update winui and winappcli listings to WinApp CLI ${pin.tag}`,
    body: `## Pull Request Checklist

- [x] I have read and followed the [CONTRIBUTING.md](https://github.com/github/awesome-copilot/blob/main/CONTRIBUTING.md) guidelines.
- [x] I have read and followed the [Guidance for submissions involving paid services](https://github.com/github/awesome-copilot/discussions/968).
- [ ] My contribution adds a new instruction, prompt, agent, skill, workflow, or canvas extension file in the correct directory.
- [ ] The file follows the required naming convention.
- [x] The content is clearly structured and follows the example format.
- [ ] I have tested my instructions, prompt, agent, skill, workflow, or canvas extension with GitHub Copilot.
- [ ] I have run \`npm start\` and verified that \`README.md\` is up to date.
- [x] I am targeting the \`main\` branch for this pull request.

---

## Description

Updates the \`winui\` and \`winappcli\` external plugin listings to [WinApp CLI ${pin.tag}](${pin.releaseUrl}).

${describeEdits(edits, pin)}

No other fields change. Both \`plugins/external.json\` and its \`.github/plugin/marketplace.json\` mirror are updated.

What users get: see the [${pin.tag} release notes](${pin.releaseUrl}).

---

## Type of Contribution

- [ ] New instruction file.
- [ ] New prompt file.
- [ ] New agent file.
- [ ] New plugin.
- [ ] New skill file.
- [ ] New agentic workflow.
- [ ] New canvas extension.
- [x] Update to existing instruction, prompt, agent, plugin, skill, workflow, or canvas extension.
- [ ] Other (please specify):

---

## Additional Notes

${automation} Both plugins are maintained in microsoft/winappCli, whose CI lints every shipped skill with the vally version this repo pins. The external plugin quality gates on this PR re-check the new ref and sha.

---

By submitting this pull request, I confirm that my contribution abides by the [Code of Conduct](../CODE_OF_CONDUCT.md) and will be licensed under the MIT License.
`,
  };
}
