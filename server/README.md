# NoteHawk Server

Your own sync and sharing server for NoteHawk. It keeps your notebooks the same on every PC you use, lets people
share notebooks with each other (as editors or viewers), and has an account for each person and a web panel to start,
stop and watch it.

- **End-to-end encrypted.** Each device encrypts your notes, pictures, templates and Trash with a key made from your
  password before sending them. Shared notebooks get their own key, given only to the people they're shared with.
  The server stores locked records and can't read any of it. Not even the person who runs the server can.
- **Optional.** NoteHawk works on its own with everything saved on the PC. Turning sync on doesn't move your data
  off the PC: each device keeps a full copy and syncs when the server can be reached.
- **Small.** One program with a SQLite database. Runs on a Windows PC, a Linux box, a Raspberry Pi, a NAS or a VPS.
- **Its own port.** 8686, so it can run next to TaskHawk Server (8585), BoardHawk Server (8486) and LedgerHawk
  Server (8484) on the same machine.

## Install

Pick one. All of them listen on port **8686** and keep their data in one folder you can back up.

### Windows

Download **NoteHawkServer-<version>-Setup.exe** from the
[latest server release](https://github.com/adamglassner/notehawk/releases?q=server-v) (or from **Bytehawk Servers** in the
Bytehawk Studio Launcher) and run it. It installs a Windows service that starts with Windows,
can open the firewall for your home network, and opens the web panel when it's done.

Data: `C:\ProgramData\NoteHawk Server`.

### Docker

```sh
docker run -d --name notehawk --restart unless-stopped \
  -p 8686:8686 -v notehawk-data:/data \
  ghcr.io/adamglassner/notehawk-server:latest
```

or with Compose, using [docker-compose.yml](docker-compose.yml): `docker compose up -d`. The image is built for
x64 and ARM64 and has a health check.

### Linux (standalone)

Download **NoteHawkServer-<version>-linux-x64.tar.gz** (or `linux-arm64` for a Raspberry Pi 4/5), unpack it and
run `sudo ./install.sh`. That installs it to `/opt/notehawk-server` as a systemd service (data in
`/var/lib/notehawk-server`). To try it without installing, run `./start-here.sh`.

### Windows without installing

Unzip **NoteHawkServer-<version>-win-x64.zip** and double-click `Start-NoteHawk-Server.cmd`. Data goes in the
`data` folder next to it. `Install-Service.ps1` turns it into a Windows service later.

## Uninstall

Uninstalling keeps the server's data (every account and everything synced) unless you choose to delete it, so a
reinstall picks up where it left off. Phones and PCs always keep their own copy.

- **Windows installer:** Start Menu → **Uninstall NoteHawk Server**, Settings → Apps, or **Get server →
  Uninstall** in the Bytehawk Studio Launcher. It asks whether to delete the data too (default: keep it).
  Silent: `"C:\Program Files\NoteHawk Server\unins000.exe" /SILENT /DELETEDATA=1` (leave out `/DELETEDATA=1`
  to keep the data).
- **Docker:** `docker rm -f notehawk`, then `docker volume rm notehawk-data` to delete the data
  (with Compose: `docker compose down`, and delete the `notehawk-data` folder).
- **Linux:** `sudo notehawk-server-uninstall` (servers installed with 0.1.0: `sudo ./uninstall.sh` from the
  download); add `--delete-data` to remove `/var/lib/notehawk-server` too.
- **Windows without installing:** close it (or run `Uninstall-Service.ps1` if you made it a service; add
  `-DeleteData` to remove the data), then delete the folder.

## First run

Open `http://<server>:8686` in a browser. The first visit asks you to create the **admin** account for the web
panel (this is separate from the NoteHawk accounts people sync with).

Then, from the panel:

1. **Invites** → create an invite code for each person, or turn on **Open sign-up** in **Settings**.
2. On the first PC: NoteHawk → **Settings → Sync & sharing → Set up sync** → enter the server address, choose
   **Create an account**, and save the recovery key it shows.
3. On your other PCs: the same, with **Sign in**.
4. To share a notebook: click **Share** above any page (or on the **Shared** page), type the other person's username
   on this server and pick **Can edit** or **Can view**. They see an invitation on their **Shared** page.

The panel's **Overview** shows the address to type on your devices, whether syncing is running, requests over the
last hour, users, devices and recent activity. **Stop** pauses syncing (devices keep their data and catch up later),
**Restart** restarts the server. **Users** lets you turn accounts off, sign out their devices, or erase what's
synced. **Shared notebooks** lists who shares with whom and how big each one is (not their names or pages, which
are encrypted), and can stop sharing one. **Logs** has the activity log and the server's own log. **Settings → Backup** downloads a copy of the
database.

## Reaching it from outside your home

The apps talk plain HTTP on your home network. To sync from anywhere, put the server behind HTTPS: a reverse proxy
(Caddy, nginx, Traefik), a tunnel (Tailscale, Cloudflare Tunnel), or built-in HTTPS with your own certificate:

| Setting | Environment variable | Default |
| --- | --- | --- |
| Port | `NH_PORT` | `8686` |
| Data folder | `NH_DATA` | `data` next to the program (`/data` in Docker) |
| HTTPS port | `NH_HTTPS_PORT` | off |
| HTTPS certificate (.pfx) | `NH_HTTPS_CERT`, `NH_HTTPS_CERT_PASSWORD` | |
| First admin, without the setup page | `NH_ADMIN_USERNAME`, `NH_ADMIN_PASSWORD` | |

The same settings can go in `appsettings.json` under `"NoteHawk"` (`Port`, `DataFolder`, `HttpsPort`,
`HttpsCertificate`, `HttpsCertificatePassword`).

## Forgotten passwords

- **A NoteHawk account:** use **Forgot your password?** in the app with the recovery key saved when the account
  was made. The server can't reset it: without the password or the recovery key, the data can't be unlocked. The
  admin can still erase the account's synced data so it can start over from a device that has it.
- **The web panel admin:** stop the server, start it once with `NH_ADMIN_USERNAME` and `NH_ADMIN_PASSWORD` set to a
  new admin, and sign in with that.

## How it works

See [PROTOCOL.md](PROTOCOL.md) for the API and the encryption. In short: records (notebooks, sections, pages,
templates, saved searches and Trash items) are sealed one by one with AES-256-GCM on the device and sent with a
timestamp. The
server gives each change a sequence number; devices send what changed and fetch everything after the last number
they saw. When two devices change the same record, the newest change wins. Deletes are kept as markers so every
device sees them. Pictures are sealed the same way. A shared notebook is a "space" with its own key and its own
records; the owner wraps that key for each person with ECDH (P-256), so only they can open it.

## Building

```sh
dotnet test server/NoteHawk.Server.Tests
dotnet run --project server/NoteHawk.Server         # http://localhost:8686
docker build -f server/Dockerfile -t notehawk-server .
```

The [Server workflow](../.github/workflows/server.yml) tests it, builds the standalone packages, the Docker image
and the Windows installer, takes screenshots of the web panel against a server with demo data, and publishes a
`server-v<version>` release (never marked "latest", so the launcher keeps installing the app) when the version in
`NoteHawk.Server.csproj` changes on `main`.
