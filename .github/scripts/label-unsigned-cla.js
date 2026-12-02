// Adds needs-author-response to external PRs whose CLA is unsigned, so the
// stale job in stale-issues.yml closes them on its normal schedule.

const LABEL = 'needs-author-response';
const MAINTAINER_LABEL = 'needs-maintainer-response';
const EXEMPT_LABEL = 'exempt-from-stale';
const MARKER = '<!-- cla-needs-author-response -->';
const INTERNAL_ASSOCIATIONS = new Set(['OWNER', 'MEMBER', 'COLLABORATOR']);
const WRITE_PERMISSIONS = new Set(['admin', 'maintain', 'write']);
const CONTRIBUTING_URL = 'https://github.com/microsoft/WinAppCli/blob/main/CONTRIBUTING.md#contributor-license-agreement-cla';

const isBot = (user) => !user || user.type === 'Bot' || /\[bot\]$/.test(user.login);

async function isExternal(github, owner, repo, pr) {
  if (isBot(pr.user) || INTERNAL_ASSOCIATIONS.has(pr.author_association)) {
    return false;
  }
  // author_association can hide private org membership, so also check repo access.
  try {
    const { data } = await github.rest.repos.getCollaboratorPermissionLevel({ owner, repo, username: pr.user.login });
    return !WRITE_PERMISSIONS.has(data.permission);
  } catch {
    return true;
  }
}

// Returns 'success', 'pending', or 'missing'. The CLA bot reports either a check run or a commit status.
async function claState(github, owner, repo, sha) {
  const { data: checks } = await github.rest.checks.listForRef({ owner, repo, ref: sha, check_name: 'license/cla' });
  const statuses = await github.paginate(github.rest.repos.listCommitStatusesForRef, { owner, repo, ref: sha, per_page: 100 });
  const claStatuses = statuses.filter((s) => s.context === 'license/cla');
  if (checks.check_runs.length === 0 && claStatuses.length === 0) {
    return 'missing';
  }
  const passed = checks.check_runs.some((c) => c.conclusion === 'success') || claStatuses[0]?.state === 'success';
  return passed ? 'success' : 'pending';
}

module.exports = async function run({ github, context, core }) {
  const { owner, repo } = context.repo;
  const prs = await github.paginate(github.rest.pulls.list, { owner, repo, state: 'open', per_page: 100 });

  for (const pr of prs) {
    const labels = pr.labels.map((l) => l.name);
    if (labels.includes(LABEL) || labels.includes(EXEMPT_LABEL) || !(await isExternal(github, owner, repo, pr))) {
      continue;
    }
    if ((await claState(github, owner, repo, pr.head.sha)) !== 'pending') {
      continue;
    }

    core.info(`#${pr.number} (@${pr.user.login}): CLA unsigned, adding ${LABEL}.`);
    await github.rest.issues.addLabels({ owner, repo, issue_number: pr.number, labels: [LABEL] });
    if (labels.includes(MAINTAINER_LABEL)) {
      await github.rest.issues.removeLabel({ owner, repo, issue_number: pr.number, name: MAINTAINER_LABEL });
    }

    // Comment once per PR; later runs only restore the label.
    const comments = await github.paginate(github.rest.issues.listComments, { owner, repo, issue_number: pr.number, per_page: 100 });
    if (!comments.some((c) => c.body?.includes(MARKER))) {
      await github.rest.issues.createComment({
        owner, repo, issue_number: pr.number,
        body: `${MARKER}\n@${pr.user.login}, this pull request can't be reviewed or merged until you sign the ` +
          `Contributor License Agreement (CLA). Follow the CLA bot's instructions above. If the CLA isn't signed, ` +
          `this PR will be closed. See [CONTRIBUTING.md](${CONTRIBUTING_URL}).`,
      });
    }
  }
};
