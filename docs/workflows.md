# Workflows and release flow

## Workflows

**Workflows**, below the sections in **Settings**, describes how changes reach a release. Start
from a template, or a blank one, and name its stages in order. Tick the repositories that follow
it; a note under each says which stage branches its remote has, as of the last fetch. Changes are
saved as you make them, except while a problem is shown. **Export for your team** writes the
workflows, without your repositories, to a file that **Import** reads.

A repository that follows a workflow takes its commit titles from it. **Delete merged branches**
keeps the stage branches. With **Moving to the next stage** set to **Review request**, the stages
are protected: a lock marks them, **Commit and push** is off, replacing commits is not offered,
and **Move changes to a new branch** takes your uncommitted work to a branch of its own, with
**Undo**. This is RepoLark's own reading of the workflow. It does not set or check any rule on
the server.

## Release flow

**Release flow**, beside **Repositories** on the home tab, shows for each repository that follows a
workflow what waits at each stage and what is not yet released. It compares what was last fetched
from the remote. **Fetch all**, beside **Edit workflow**, brings every repository of the open workflow up to
date, each from the remote it is compared with, and **Stop** ends it. It opens no sign-in window; a row's
**Fetch** may. A count is flagged once its oldest commit is older than the stage allows. Select a count to
see its commits and **Copy list**.

For the next step, **Create pull request** (or **merge request**) opens your host's page, and
**Draft release** opens its new-release page with the next version filled in; GitHub and GitLab
have one. With **Moving to the next stage** set to **Direct merge**, **Merge into** the next stage
fetches first and asks before it pushes anything. The merge is made in a temporary worktree, so your
branch and files stay as they are and your Git hooks run. A conflict or a hook that refuses stops
it and nothing is pushed. A hook that needs files Git does not track, such as installed packages,
will not find them there.

## Missing commits

**Missing commits** are changes made straight on a later stage, such as a hotfix on `main`, that the
first stage lacks, so a later release could undo them. A repository that has any says so under its
name. Select that to list them, then merge the later stage back (as a request or a direct merge,
like any other move) or **Cherry-pick** them to a new branch from the first stage. Cherry-pick
switches that repository to the new branch, needs a clean working tree and pushes nothing. **Not
needed** hides a commit for that repository, with **Undo**. Each commit is tried on the first stage
without touching your files, so changes that were cherry-picked or squashed across are not listed.
A change that was reverted on the stage it was made on still is. Only the newest 500 candidates on
each stage are tried, and the check needs Git 2.40 or later.
