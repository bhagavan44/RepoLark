# Settings

## Preferences

The sliders button in the title bar (**Ctrl+,**, **Cmd+,** on macOS) opens **Settings**: what
RepoLark shows when it starts, theme, interface size, how diffs are drawn, the
repositories you trust, and the shortcuts. Changes are saved as you make them. Under **About**
you can export, import or restore your settings. An export holds preferences only, never your
trusted repositories.

## Git identity and hosts

**Settings > Git** reads and writes your global Git config, and only these keys: `user.name`,
`user.email`, `commit.gpgsign` and `includeIf "gitdir:…"` rules for a different identity by folder.
Each folder identity is kept in a `.gitconfig-repolark-…` file beside your global config. You can
also choose which Git program RepoLark runs. **Hosts** says what kind of server your own
addresses are.
