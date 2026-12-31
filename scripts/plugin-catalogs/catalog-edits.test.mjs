import { test } from 'node:test';
import assert from 'node:assert/strict';
import { parseReleaseTag, pinCatalog, addChangelogEntry } from './catalog-edits.mjs';

const pin = {
  tag: 'v0.9.0',
  version: '0.9.0',
  sha: '1111111111111111111111111111111111111111',
  releaseUrl: 'https://github.com/microsoft/winappCli/releases/tag/v0.9.0',
};

const json = data => JSON.stringify(data, null, 2) + '\n';

const catalog = (winuiSource, winappSource, versions = ['0.8.0', '0.8.0']) => json({
  name: 'catalog',
  plugins: [
    { name: 'other', version: '1.0.0', source: './plugins/other' },
    { name: 'winui', version: versions[0], source: winuiSource, category: 'windows' },
    { name: 'winappcli', version: versions[1], source: winappSource },
  ],
});

test('only full release tags are pinned', () => {
  assert.deepEqual(parseReleaseTag('v0.9.0'), { tag: 'v0.9.0', version: '0.9.0' });
  for (const tag of ['v1.0.0-preview.1', '0.9.0', 'v0.9', 'main']) {
    assert.throws(() => parseReleaseTag(tag), /not a release tag/);
  }
});

test('pins ref, sha and version, adding a missing ref right before sha', () => {
  const before = catalog(
    { source: 'github', repo: 'microsoft/winappCli', path: 'plugins/winui/agent-plugin', sha: 'a'.repeat(40) },
    { source: 'git-subdir', url: 'https://github.com/microsoft/winappCli.git', path: 'plugins/winapp', ref: 'v0.8.0', sha: 'b'.repeat(40) },
  );
  const expected = catalog(
    { source: 'github', repo: 'microsoft/winappCli', path: 'plugins/winui/agent-plugin', ref: 'v0.9.0', sha: pin.sha },
    { source: 'git-subdir', url: 'https://github.com/microsoft/winappCli.git', path: 'plugins/winapp', ref: 'v0.9.0', sha: pin.sha },
    ['0.9.0', '0.9.0'],
  );

  const result = pinCatalog(before, 'catalog.json', pin);

  assert.equal(result.text, expected);
  assert.deepEqual(result.changes.winui.map(c => [c.field, c.from]), [
    ['version', '0.8.0'], ['source.ref', undefined], ['source.sha', 'a'.repeat(40)],
  ]);
});

test('an already pinned catalog is left unchanged', () => {
  const source = { source: 'github', repo: 'microsoft/WinAppCli', path: 'plugins/winapp', ref: pin.tag, sha: pin.sha };
  const before = catalog(source, source, ['0.9.0', '0.9.0']);

  const result = pinCatalog(before, 'catalog.json', pin);

  assert.equal(result.text, before);
  assert.deepEqual(result.changes, {});
});

test('never moves a pin back to an older release', () => {
  const newer = { source: 'github', repo: 'microsoft/winappCli', path: 'plugins/winapp', ref: 'v1.0.0', sha: 'c'.repeat(40) };
  const before = catalog(newer, newer, ['1.0.0', '1.0.0']);

  const result = pinCatalog(before, 'catalog.json', pin);

  assert.equal(result.text, before);
  assert.deepEqual(result.newerPins, { winui: '1.0.0', winappcli: '1.0.0' });
});

test('refuses a listing that installs from another repo', () => {
  const before = catalog(
    { source: 'github', repo: 'microsoft/win-dev-skills', path: 'plugins/winui', sha: 'a'.repeat(40) },
    { source: 'github', repo: 'microsoft/winappCli', path: 'plugins/winapp', sha: 'b'.repeat(40) },
  );
  assert.throws(() => pinCatalog(before, 'catalog.json', pin), /installs from 'microsoft\/win-dev-skills'/);
});

test('refuses a file an automated edit would reformat', () => {
  const source = { source: 'github', repo: 'microsoft/winappCli', path: 'plugins/winapp', sha: 'a'.repeat(40) };
  const fourSpaces = JSON.stringify(JSON.parse(catalog(source, source)), null, 4) + '\n';
  assert.throws(() => pinCatalog(fourSpaces, 'catalog.json', pin), /formatting/);
});

const changelog = sections => `# Changelog

## [Unreleased]

<!-- comment -->
${sections}
## [0.7.1] — 2026-09-30

- Old entry.
`;

test('adds the changelog bullet first under Unreleased > Changed', () => {
  const before = changelog('\n### Added\n\n- New thing.\n\n### Changed\n\n- Other change.\n');

  const after = addChangelogEntry(before, pin);

  assert.equal(after, changelog(
    '\n### Added\n\n- New thing.\n\n### Changed\n\n' +
    '- **`winui` and `winappcli` plugins** move to WinApp CLI 0.9.0, pinned to\n' +
    `  microsoft/winappCli \`v0.9.0\` ([release notes](${pin.releaseUrl})).\n` +
    '- Other change.\n'));
});

test('creates the Changed subsection after Added when it is missing', () => {
  const before = changelog('\n### Added\n\n- New thing.\n\n### Removed\n\n- Gone.\n');

  const after = addChangelogEntry(before, pin);

  assert.match(after, /- New thing\.\n\n### Changed\n\n- \*\*`winui`[^]*release notes[^\n]*\n\n### Removed\n/);
});

test('leaves the changelog alone when Unreleased already mentions the pin', () => {
  const before = changelog('\n### Changed\n\n- `winui` is pinned to microsoft/winappCli `v0.9.0`.\n');
  assert.equal(addChangelogEntry(before, pin), before);
});
