#!/usr/bin/env bash
# Installs NoteHawk Server as a systemd service:  sudo ./install.sh
# Program: /opt/notehawk-server   Data: /var/lib/notehawk-server   Port: 8686
set -euo pipefail
if [ "$(id -u)" -ne 0 ]; then echo "Run this with sudo: sudo ./install.sh"; exit 1; fi
here="$(cd "$(dirname "$0")" && pwd)"

id notehawk >/dev/null 2>&1 || useradd --system --home /var/lib/notehawk-server --shell /usr/sbin/nologin notehawk
mkdir -p /opt/notehawk-server /var/lib/notehawk-server
systemctl stop notehawk-server 2>/dev/null || true
cp -r "$here/NoteHawkServer" "$here/wwwroot" /opt/notehawk-server/
[ -f /opt/notehawk-server/appsettings.json ] || cp "$here/appsettings.json" /opt/notehawk-server/
chmod +x /opt/notehawk-server/NoteHawkServer
chown -R notehawk:notehawk /var/lib/notehawk-server
cp "$here/notehawk-server.service" /etc/systemd/system/
install -m 755 "$here/uninstall.sh" /usr/local/sbin/notehawk-server-uninstall
systemctl daemon-reload
systemctl enable --now notehawk-server

ip=$(hostname -I 2>/dev/null | awk '{print $1}')
echo
echo "NoteHawk Server is running."
echo "  Web panel:  http://${ip:-localhost}:8686"
echo "  Status:     systemctl status notehawk-server"
echo "  Logs:       journalctl -u notehawk-server -f"
echo "  Uninstall:  sudo notehawk-server-uninstall   (add --delete-data to remove the data too)"
echo "If a firewall is on, allow port 8686 (for example: sudo ufw allow 8686/tcp)."
