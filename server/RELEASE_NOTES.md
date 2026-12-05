Your own sync and sharing server for NoteHawk: keeps your notebooks the same on every PC you use and lets people share notebooks with each other, with an account for each person and a web panel to run it. Everything is end-to-end encrypted: devices lock it before sending, so the server can't read your notes. See [server/README.md](https://github.com/adamglassner/notehawk/blob/main/server/README.md) for setup.

- **Windows**: NoteHawkServer-<version>-Setup.exe installs a Windows service (or get it from Bytehawk Servers in the Bytehawk Studio Launcher).
- **Linux / Raspberry Pi**: NoteHawkServer-<version>-linux-x64.tar.gz or -linux-arm64.tar.gz, then `sudo ./install.sh`.
- **Docker**: `docker run -d --name notehawk --restart unless-stopped -p 8686:8686 -v notehawk-data:/data ghcr.io/adamglassner/notehawk-server:latest`

Then open `http://<server>:8686` to create the admin account, and make an invite for each person (or turn on open sign-up). In NoteHawk: Settings → Sync & sharing.

## What's new

- 1.2.0: people who can only view a shared notebook can comment on its pages (NoteHawk 0.8).
- 1.1.0: files can be up to 100 MB (for NoteHawk 0.7's attachments).

- First release. Accounts with invites or open sign-up, end-to-end encrypted sync of notebooks, sections, pages, pictures, templates, saved searches and the Trash; shared notebooks with Can edit / Can view, invitations, and end-to-end encrypted keys for each shared notebook; recovery keys; a web panel (overview, users, shared notebooks, devices, invites, settings, logs, backup, stop and restart); Windows service, Linux systemd service and Docker image for x64 and ARM64. Needs NoteHawk 0.6.0 or later.
