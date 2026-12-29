# Pull requests

## Connect an account

**Accounts for pull requests**, also under **Hosts**, connects a GitHub account or an Azure DevOps organization. It is optional: without
one RepoLark asks these hosts nothing except through Git, and nothing else depends on it. Paste a fine-grained
personal access token with **Pull requests: Read and write** and **Metadata: Read**; with **Checks** and
**Commit statuses: Read** RepoLark can also show whether checks passed. The token is kept in Windows
Credential Manager, the macOS Keychain or the Linux Secret Service, never in a file, a log or an export.
Where there is none, it can stay until RepoLark closes. **Disconnect** removes it from this computer; revoke
it on the host to end it. A GitHub server of your own is offered once you give its address that type.

On **Azure DevOps** each organization is connected by itself, so several can be at once. Those of repositories
you opened are listed, and **Add organization** takes a name or an address, also one at `visualstudio.com`. Paste a
personal access token with **Code: Read & write**; with **Build: Read** RepoLark also shows pipelines. Azure
DevOps Server, on a host of your own, is not supported.

## List and create

**Pull requests**, beside **Stashes**, appears for a repository with a remote on a connected host. It asks
the host when you open it or press a button, and never in the background. It lists the open pull requests
with their branches, reviews and checks, each with a link to its page. On Azure DevOps it also names
reviewers and their votes, branch policies and pipeline runs, and says when it may not read them. If a remote leads
to several repositories, you choose which one to show. **New pull request…** needs a branch
whose commits are all pushed and leads to **Push** if they are not. You choose the repository and branch
to merge into, which for a fork is where it came from, and write a title and a description, filled in from
the template in the repository if there is one. On Azure DevOps you can also tick reviewers from the latest
pull requests there. RepoLark checks both ends again and sends it once. If the
answer is lost it looks whether the pull request is there, and does not send it again by itself.
