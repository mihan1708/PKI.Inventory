# Git workflow

- Treat this project as a Git-managed repository. Check `git status` before editing and preserve any existing user changes.
- Make each bug fix or feature in a focused change. Use a short-lived branch from `main` when the task can be isolated; return to `main` only after the change is ready.
- Review the diff before committing. Keep credentials, local configuration, database backups, generated documents, and other operational data out of Git.
- Run the relevant validation for the change. Do not add or run tests unless the user asks for tests or verification.
- When the change is complete, create a concise commit so it can be reverted cleanly. Push the commit to `origin` unless the user asks to keep it local.
