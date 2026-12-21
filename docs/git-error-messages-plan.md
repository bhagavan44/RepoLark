# Plan: show Git's message with errors

Status: done, after step 12 of [the redesign plan](refactor-plan.md). It does not depend on step 13.

Two additions to the design below: the home tab's "Cannot run Git" note shows Git's text too, and in a
short window the workspace header shows as few as three lines before scrolling, so that the Changes view
keeps its commit box.

## Goal

[UI spec](ui-spec.md) section 4 asks for errors inline "with the git message". Step 11 put errors
inline, but `GitReader` discards Git's error output, so only RepoLark's own message appears.

After this change, an error note shows RepoLark's message first and Git's own text under it. For
example, a folder owned by another user would show Git's "detected dubious ownership" explanation
instead of only "Cannot read status. Check folder access and ownership."

This changes Core and Git, so it sits outside the redesign's UI-only scope.

## Design

### Core

Add `GitException : IOException` with a `Detail` string, which holds Git's sanitized text. Because it
is an `IOException`, every existing `catch` keeps working.

### Git

In `GitReader.RunLimitedAsync`:

- Read standard error into a bounded buffer instead of `Stream.Null`. Keep draining it to the end, so
  Git never blocks on a full pipe.
- Keep the last 8 KiB. When text is cut, drop the first partial line, so that half a URL cannot slip
  past the sanitizer.
- On a non-zero exit, throw `GitException`. Output on a successful exit is ignored.

Sanitize inside `RepoLark.Git`, so that raw text never leaves the project:

| Remove | Example |
| --- | --- |
| User and password in a URL | `https://user:token@host/repo` becomes `https://host/repo` |
| URL query strings | `?access_token=…` |
| `Authorization` header values | `Authorization: Bearer …` |
| Terminal escape codes and control characters, except line breaks | |

Today's commands are local reads, so a credential in this output is unlikely. The rules matter more
once fetch and push exist.

### Desktop

- `ErrorNote` gets a `Detail` line: selectable so it can be copied, wrapped, scrolling after about
  eight lines, in Inter and the `Text` color. Clearing the message clears it too.
- `WorkspaceView` fills `Detail` from the exception, in whichever area already shows the error.
- On the home tab, a row has no room for the text, so it goes in the tooltip of "Cannot read status".
- Git's text is only displayed. RepoLark does not log or save it, and never runs a command it suggests.

Errors that do not come from a failed Git command, such as the 2 MiB preview limit or a missing
folder, look as they do now. Git's text appears in whatever language Git is set to.

## Tests

| Where | Checks |
| --- | --- |
| Integration | Each sanitizer rule, including text cut in the middle of a URL |
| Integration | A disposable repository with a broken `.git/config` throws `GitException`, and `Detail` names the fault |
| Desktop | The detail appears in the failing area and is gone after the next successful read |

## What to check

Put an invalid line in the `.git/config` of a throwaway repository and press F5. Git's message should
appear under the header. Remove the line and refresh; the error should go away.
