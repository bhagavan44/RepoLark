# Resolve conflicts

When a merge, rebase, cherry-pick or revert stops on conflicts, whether here or
in a terminal, **Changes** lists the files to resolve. **Keep mine** and the
**Take** button replace the whole file with one side, and ask first if you have
edited it. **Resolve here…** shows your version and theirs side by side with the
result below. For each conflict, take either version, take both in either order, or
edit the text; Alt+Down and Alt+Up go to the next and previous one left, and
**Before** shows the lines as they were. **Save** writes the file, with **Undo**, and
leaves the last two steps to you: mark it resolved, then finish. It refuses to save
when the file or its sides changed meanwhile, and **Cancel** leaves the file as it
was. It works on UTF-8 text up to 5 MiB that no Git filter rewrites, and keeps line
endings. For other files, take a side or use your editor.
**Open in editor** opens the file in your text editor; once the conflict
markers are gone, **Mark resolved** stages it, and asks first while markers remain.
When one side deleted the file, **Keep file as it is** or, once it is gone from the
disk, **Accept deletion** takes its place. **Undo choice** brings a conflict
back. **Finish merge** (or **Continue rebase**, and so on) completes the work,
and **Abort** returns to where you were. It first names the resolutions and edits
you would lose, and is refused when it would also lose other work, such as files
you staged separately. A merge that a Git hook stopped is shown here too, to finish
or abort. After a pull that conflicted, select
**Push** once you have finished.

Until then RepoLark does not switch or create branches, cherry-pick, revert or
pull, and commits only to finish a merge with every file resolved. It checks
again just before writing, in case another program stopped something since the
screen was read, and keeps your commit message. It reads the state again when
you return to the window. It cannot finish patches being applied with
`git am`, or a state it does not recognize; it says what to run in a terminal.
