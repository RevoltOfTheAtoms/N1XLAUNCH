# N1XLaunch Dev

Everything a developer needs is in the docs, for people and AI alike. Read these before changing anything:

- [docs/code.md](docs/code.md): how the code works, where to make a change and what is easy to break
- [docs/development.md](docs/development.md): branches, rules, tests and releases

Only for AI:

- Put new knowledge in `docs/`, not here. A person must be able to maintain this project without AI.
- When asked for a change, do all of it: code, test, docs and a draft pull request. Ask first only if it changes what users
  see in a way they did not ask for, or could lose their settings. Do not add unrelated fixes or features.
- Run `/code-review` on a substantial change before pushing it.
- Nothing goes to the original repository unless the owner of this fork asks for it.
- Never put a link to a Claude session in a commit, a pull request or a file. `.claude/settings.json` turns off the setting that
  adds it.
