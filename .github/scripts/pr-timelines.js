// Enforces the PR timelines in CONTRIBUTING.md for external contributors:
// close if the CLA is unsigned after 7 days; move to draft when a review
// thread waits on the author for 7 days; close when it waits 30 days.

const DAY_MS = 24 * 60 * 60 * 1000;
const CLA_DAYS = 7;
const DRAFT_DAYS = 7;
const CLOSE_DAYS = 30;
const EXEMPT_LABEL = 'exempt-from-stale';
const INTERNAL_ASSOCIATIONS = new Set(['OWNER', 'MEMBER', 'COLLABORATOR']);
const WRITE_PERMISSIONS = new Set(['admin', 'maintain', 'write']);
const CONTRIBUTING_URL = 'https://github.com/microsoft/WinAppCli/blob/main/CONTRIBUTING.md';

const daysSince = (iso, now) => (now - new Date(iso).getTime()) / DAY_MS;
const isBot = (user) => !user || user.type === 'Bot' || user.__typename === 'Bot' || /\[bot\]$/.test(user.login);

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

// Returns the time of the oldest reviewer reply still waiting on the author, or null.
async function oldestPendingReply(github, owner, repo, number, authorLogin) {
  const result = await github.graphql(
    `query($owner: String!, $repo: String!, $number: Int!) {
      repository(owner: $owner, name: $repo) {
        pullRequest(number: $number) {
          reviewThreads(first: 100) {
            nodes { isResolved comments(last: 1) { nodes { createdAt author { __typename login } } } }
          }
        }
      }
    }`,
    { owner, repo, number }
  );
  let oldest = null;
  for (const thread of result.repository.pullRequest.reviewThreads.nodes) {
    const last = thread.comments.nodes[0];
    if (thread.isResolved || !last || isBot(last.author) || last.author.login === authorLogin) {
      continue;
    }
    if (!oldest || last.createdAt < oldest) {
      oldest = last.createdAt;
    }
  }
  return oldest;
}

module.exports = async function run({ github, context, core, dryRun = false, now = Date.now() }) {
  const { owner, repo } = context.repo;
  const prs = await github.paginate(github.rest.pulls.list, { owner, repo, state: 'open', per_page: 100 });
  const prefix = dryRun ? '[dry run] ' : '';

  const comment = (number, body) => github.rest.issues.createComment({ owner, repo, issue_number: number, body });
  const close = async (number, body) => {
    await comment(number, body);
    await github.rest.pulls.update({ owner, repo, pull_number: number, state: 'closed' });
  };

  for (const pr of prs) {
    const label = `#${pr.number} (@${pr.user?.login})`;
    if (pr.labels.some((l) => l.name === EXEMPT_LABEL) || !(await isExternal(github, owner, repo, pr))) {
      continue;
    }
    const author = pr.user.login;

    const cla = await claState(github, owner, repo, pr.head.sha);
    if (cla === 'missing') {
      core.warning(`${label}: no license/cla check found; skipping the CLA rule.`);
    } else if (cla === 'pending' && daysSince(pr.created_at, now) >= CLA_DAYS) {
      core.info(`${prefix}${label}: closing, CLA not signed after ${CLA_DAYS} days.`);
      if (!dryRun) {
        await close(pr.number,
          `@${author}, this pull request is being closed because the Contributor License Agreement (CLA) ` +
          `was not signed within ${CLA_DAYS} days of opening it. After you sign the CLA, you can reopen this PR ` +
          `or open a new one. See [CONTRIBUTING.md](${CONTRIBUTING_URL}#contributor-license-agreement-cla).`);
      }
      continue;
    }

    const pendingSince = await oldestPendingReply(github, owner, repo, pr.number, author);
    if (!pendingSince) {
      continue;
    }
    const waited = daysSince(pendingSince, now);
    if (waited >= CLOSE_DAYS) {
      core.info(`${prefix}${label}: closing, review comments unaddressed for ${Math.floor(waited)} days.`);
      if (!dryRun) {
        await close(pr.number,
          `@${author}, this pull request is being closed because review comments have not been addressed ` +
          `in ${CLOSE_DAYS} days. If you'd like to continue, address the comments and reopen this PR. ` +
          `See [CONTRIBUTING.md](${CONTRIBUTING_URL}#responding-to-review-feedback).`);
      }
    } else if (waited >= DRAFT_DAYS && !pr.draft) {
      core.info(`${prefix}${label}: moving to draft, review comments unaddressed for ${Math.floor(waited)} days.`);
      if (!dryRun) {
        await github.graphql(
          `mutation($id: ID!) { convertPullRequestToDraft(input: { pullRequestId: $id }) { clientMutationId } }`,
          { id: pr.node_id }
        );
        await comment(pr.number,
          `@${author}, this pull request has been moved to draft because review comments have not been ` +
          `addressed in ${DRAFT_DAYS} days. Reply to or resolve each open review thread, then mark the PR ` +
          `ready for review. If comments are still unaddressed after ${CLOSE_DAYS} days, the PR will be closed. ` +
          `See [CONTRIBUTING.md](${CONTRIBUTING_URL}#responding-to-review-feedback).`);
      }
    }
  }
};
