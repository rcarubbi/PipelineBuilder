# Local daemon account

Internal admin account for agents to sign in during UI verification (local compose DB only).

- Email: `daemon@localhost`
- Password: stored in `.opencode-daemon-account.local.txt` (repo root, gitignored)
- Created by inserting a row into `AspNetUsers` plus the admin role in `AspNetUserRoles` (Identity PBKDF2 hash), because `--create-admin` only creates the first admin and needs a TTY.
- Screenshots: `playwright-core` with `channel: 'msedge'` against `npx vite --port 5199` (proxies `/api` to `localhost:5050`). Set `localStorage['pipeline-builder-theme']='dark'` for dark mode.
