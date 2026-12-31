// Keeps needs-author-response in sync on PRs. Adds it to external PRs with an
// unsigned CLA or a reviewer reply the author hasn't answered; removes it from
// any PR once the author comments or pushes and nothing is still waiting.

const LABEL = 'needs-author-response';
const MAINTAINER_LABEL = 'needs-maintainer-response';
const STALE_LABEL = 'stale';
const EXEMPT_LABEL = 'exempt-from-stale';
const CLA_MARKER = '<!-- cla-needs-author-response -->';
const INTERNAL_ASSOCIATIONS = new Set(['OWNER', 'MEMBER', 'COLLABORATOR']);
const WRITE_PERMISSIONS = new Set(['admin', 'maintain', 'write']);
const CONTRIBUTING_URL = 'https://github.com/microsoft/WinAppCli/blob/main/CONTRIBUTING.md';

const isBot = (user) => !user || user.type === 'Bot' || user.__typename === 'Bot' || /\[bot\]$/.test(user.login);
const latest = (dates) => dates.filter(Boolean).sort().pop() ?? null;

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

// The CLA bot reports either a check run or a commit status named license/cla.
async function claUnsigned(github, owner, repo, sha) {
  const { data: checks } = await github.rest.checks.listForRef({ owner, repo, ref: sha, check_name: 'license/cla' });
  const statuses = await github.paginate(github.rest.repos.listCommitStatusesForRef, { owner, repo, ref: sha, per_page: 100 });
  const claStatuses = statuses.filter((s) => s.context === 'license/cla');
  if (checks.check_runs.length === 0 && claStatuses.length === 0) {
    return false;
  }
  return !(checks.check_runs.some((c) => c.conclusion === 'success') || claStatuses[0]?.state === 'success');
}

async function activity(github, owner, repo, number, author) {
  const { repository } = await github.graphql(
    `query($owner: String!, $repo: String!, $number: Int!) {
      repository(owner: $owner, name: $repo) {
        pullRequest(number: $number) {
          reviewThreads(first: 100) {
            nodes { isResolved comments(last: 1) { nodes { createdAt author { __typename login } } } }
          }
          comments(last: 50) { nodes { createdAt author { login } } }
          reviews(last: 50) { nodes { submittedAt author { login } } }
          commits(last: 1) { nodes { commit { committedDate } } }
          timelineItems(last: 50, itemTypes: [LABELED_EVENT]) { nodes { ... on LabeledEvent { createdAt actor { __typename login } label { name } } } }
        }
      }
    }`,
    { owner, repo, number }
  );
  const pr = repository.pullRequest;
  const byAuthor = (nodes, field) => nodes.filter((n) => n.author?.login === author).map((n) => n[field]);
  const lastAuthorActivity = latest([
    ...byAuthor(pr.comments.nodes, 'createdAt'),
    ...byAuthor(pr.reviews.nodes, 'submittedAt'),
    ...pr.reviewThreads.nodes.flatMap((t) => byAuthor(t.comments.nodes, 'createdAt')),
    pr.commits.nodes[0]?.commit.committedDate,
  ]);
  // A thread waits on the author while it's unresolved and a human reviewer spoke after the author last acted.
  const reviewPending = pr.reviewThreads.nodes.some((t) => {
    const last = t.comments.nodes[0];
    return !t.isResolved && last && !isBot(last.author) && last.author.login !== author &&
      (!lastAuthorActivity || last.createdAt > lastAuthorActivity);
  });
  const labeled = pr.timelineItems.nodes.filter((e) => e.label?.name === LABEL).pop();
  return { lastAuthorActivity, reviewPending, labeledAt: labeled?.createdAt ?? null, botLabeled: Boolean(labeled) && isBot(labeled.actor) };
}

async function sync(github, owner, repo, pr, core) {
  const labels = pr.labels.map((l) => l.name);
  if (labels.includes(EXEMPT_LABEL) || isBot(pr.user)) {
    return;
  }
  const author = pr.user.login;
  const hasLabel = labels.includes(LABEL);
  const external = await isExternal(github, owner, repo, pr);
  const cla = external && (await claUnsigned(github, owner, repo, pr.head.sha));
  const { lastAuthorActivity, reviewPending, labeledAt, botLabeled } = await activity(github, owner, repo, pr.number, author);
  const waiting = cla || (external && reviewPending);
  // A bot label clears once nothing waits; a maintainer's label needs the author to act after it.
  const responded = botLabeled || (lastAuthorActivity && labeledAt && lastAuthorActivity > labeledAt);

  if (waiting && !hasLabel) {
    core.info(`#${pr.number} (@${author}): adding ${LABEL} (${cla ? 'CLA unsigned' : 'unanswered review comments'}).`);
    await github.rest.issues.addLabels({ owner, repo, issue_number: pr.number, labels: [LABEL] });
    if (labels.includes(MAINTAINER_LABEL)) {
      await github.rest.issues.removeLabel({ owner, repo, issue_number: pr.number, name: MAINTAINER_LABEL });
    }
    if (cla) {
      // Comment about the CLA only once per PR.
      const comments = await github.paginate(github.rest.issues.listComments, { owner, repo, issue_number: pr.number, per_page: 100 });
      if (comments.some((c) => c.body?.includes(CLA_MARKER))) {
        return;
      }
    }
    await github.rest.issues.createComment({
      owner, repo, issue_number: pr.number,
      body: cla
        ? `${CLA_MARKER}\n@${author}, this pull request can't be reviewed or merged until you sign the Contributor ` +
          `License Agreement (CLA). Follow the CLA bot's instructions above. If the CLA isn't signed, this PR will be ` +
          `closed. See [CONTRIBUTING.md](${CONTRIBUTING_URL}#contributor-license-agreement-cla).`
        : `@${author}, a reviewer is waiting on you. Reply to or resolve the open review comments, or push a fix. ` +
          `If there's no activity, this PR will be closed. See [CONTRIBUTING.md](${CONTRIBUTING_URL}#responding-to-review-feedback).`,
    });
  } else if (!waiting && hasLabel && responded) {
    core.info(`#${pr.number} (@${author}): author responded, removing ${LABEL}.`);
    await github.rest.issues.removeLabel({ owner, repo, issue_number: pr.number, name: LABEL });
    // The stale job skips PRs without LABEL, so it can't clear its own label here.
    if (labels.includes(STALE_LABEL)) {
      await github.rest.issues.removeLabel({ owner, repo, issue_number: pr.number, name: STALE_LABEL });
    }
    if (!labels.includes(MAINTAINER_LABEL)) {
      await github.rest.issues.addLabels({ owner, repo, issue_number: pr.number, labels: [MAINTAINER_LABEL] });
    }
  } else if (hasLabel && labels.includes(MAINTAINER_LABEL)) {
    core.info(`#${pr.number} (@${author}): waiting on author, removing ${MAINTAINER_LABEL}.`);
    await github.rest.issues.removeLabel({ owner, repo, issue_number: pr.number, name: MAINTAINER_LABEL });
  }
}

module.exports = async function run({ github, context, core, prNumber }) {
  const { owner, repo } = context.repo;
  const prs = prNumber
    ? [(await github.rest.pulls.get({ owner, repo, pull_number: prNumber })).data]
    : await github.paginate(github.rest.pulls.list, { owner, repo, state: 'open', per_page: 100 });
  for (const pr of prs) {
    if (pr.state === 'open') {
      await sync(github, owner, repo, pr, core);
    }
  }
};
