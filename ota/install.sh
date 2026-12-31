#!/usr/bin/env bash
set -euo pipefail
if [ "$EUID" -ne 0 ] || [ "$#" -lt 1 ] || [ "$#" -gt 2 ]; then
  echo "Usage: sudo ./ota/install.sh <broker LAN IPv4> [HTTPS port, default 8443]"; exit 2
fi
here=$(cd "$(dirname "$0")" && pwd)
secrets="$here/../broker/secrets"
port=${2:-8443}
[[ "$port" =~ ^[0-9]{1,5}$ ]] || { echo "Invalid HTTPS port"; exit 2; }
python3 "$here/check_bind.py" "$1" "$port" --validate-only
# Verify certificate identity before copying the private key.
openssl verify -CAfile "$secrets/ca.crt" -verify_ip "$1" "$secrets/server.crt"
password=$(sed -n 's/^display=//p' "$secrets/credentials.env")
[[ "$password" =~ ^[0-9a-f]{48}$ ]] || { echo "Missing bootstrapped display credential"; exit 1; }
# Stop only our own previously installed unit, never an unrelated port owner.
if systemctl cat zatch-ota.service >/dev/null 2>&1; then
  systemctl stop zatch-ota.service
fi
python3 "$here/check_bind.py" "$1" "$port"
id zatch-ota >/dev/null 2>&1 || useradd --system --home-dir /opt/zatch-ota --shell /usr/sbin/nologin zatch-ota
install -d -o root -g zatch-ota -m 0750 /opt/zatch-ota
install -d -o root -g zatch-ota -m 2750 /var/lib/zatch-ota
install -o root -g zatch-ota -m 0640 "$here/server.py" "$here/publish.py" "$secrets/server.crt" "$secrets/server.key" /opt/zatch-ota/
umask 077
printf '%s\n' "$password" > /opt/zatch-ota/display.password
printf 'OTA_BIND=%s\nOTA_PORT=%s\n' "$1" "$port" > /opt/zatch-ota/config.env
chown root:zatch-ota /opt/zatch-ota/display.password
chmod 640 /opt/zatch-ota/display.password
install -m 0644 "$here/zatch-ota.service" /etc/systemd/system/zatch-ota.service
systemctl daemon-reload
systemctl reset-failed zatch-ota.service 2>/dev/null || true
systemctl enable --now zatch-ota
# Check the actual TLS listener (no credentials sent) before reporting success.
if ! python3 - "$1" "$port" "$secrets/ca.crt" <<'HEALTH'
import http.client, ssl, sys, time
context = ssl.create_default_context(cafile=sys.argv[3])
for _ in range(10):
    conn = http.client.HTTPSConnection(sys.argv[1], int(sys.argv[2]), context=context, timeout=1)
    try:
        conn.request("HEAD", "/firmware.bin")
        response = conn.getresponse()
        if response.status == 401 and response.getheader("WWW-Authenticate") == 'Basic realm="Zatch OTA"':
            sys.exit(0)
    except (OSError, http.client.HTTPException):
        pass
    finally:
        conn.close()
    time.sleep(.5)
sys.exit("OTA listener did not pass the TLS and authentication-challenge readiness check.")
HEALTH
then
  systemctl stop zatch-ota
  journalctl -u zatch-ota -n 20 --no-pager
  exit 1
fi
echo "Private OTA endpoint: https://$1:$port/firmware.bin"
