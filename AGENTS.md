# N1XLaunch Dev

Everything a developer needs is in the docs, for people and AI alike. Work on the `dev` branch: `main` is a copy of another
project. Only a change for that project and some patches [start elsewhere](docs/development.md#branches). Read these before
changing anything:

- [docs/code.md](docs/code.md): how the code works, where to make a change and what is easy to break
- [docs/development.md](docs/development.md): branches, rules, [checks at each stage](docs/development.md#checks-at-each-stage),
  tests and releases
- [SECURITY.md](SECURITY.md): what counts as a security problem here

To see where the work stands, look at the open pull requests, `git log origin/dev` and the first lines of `src/whats-new.txt`.

Only for AI:

- Follow the checks at each stage without being told. Afterwards, say which ones ran and which did not.
- Ask the person you work for before you push or open a pull request. Only the owner of the repository
  decides on a merge or a release. A yes to one step is not a yes to the next.
- When asked for a change, do all of it: code, test and docs. Keep it small, without unrelated fixes or features. Ask first only
  if it changes what users see in a way they did not ask for, or could lose their settings.
- Never touch the launcher that is installed on the PC, its settings or the tools it found. Try a build with
  `N1XLAUNCH_DATA`, as the guide says.
- Put new knowledge in `docs/`, not here. A person must be able to maintain this project without AI.
- Nothing goes to the original repository unless the owner of this fork asks for it.
- Never put a link to an AI session in a commit, a pull request or a file. For Claude Code, `.claude/settings.json` turns off the
  setting that adds it.

If you have skills, these fit the checks. Without them, do the same check by hand:

| Check | Skill |
|---|---|
| Code review | `code-review` |
| Security review | `security-review`, and `sharp-edges` for settings that are easy to get wrong |
| Design and accessibility | `design-critique` and `accessibility-review` |
| What's new and release notes | `humanizer` |
