#!/usr/bin/env bash
set -euo pipefail
if [ "$EUID" -ne 0 ] || [ "$#" -ne 1 ]; then
  echo "Usage: sudo ./ota/install.sh <broker LAN IPv4>"; exit 2
fi
# Reject wildcard/public bindings, hostnames and malformed input.
python3 - "$1" <<'PY'
import ipaddress, sys
ip = ipaddress.IPv4Address(sys.argv[1])
if not any(ip in ipaddress.IPv4Network(net) for net in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16")):
    raise SystemExit("Bind to a private LAN IPv4 address")
PY
here=$(cd "$(dirname "$0")" && pwd)
secrets="$here/../broker/secrets"
# Verify certificate identity before copying the private key.
openssl verify -CAfile "$secrets/ca.crt" -verify_ip "$1" "$secrets/server.crt"
password=$(sed -n 's/^display=//p' "$secrets/credentials.env")
[[ "$password" =~ ^[0-9a-f]{48}$ ]] || { echo "Missing bootstrapped display credential"; exit 1; }
id zatch-ota >/dev/null 2>&1 || useradd --system --home-dir /opt/zatch-ota --shell /usr/sbin/nologin zatch-ota
install -d -o root -g zatch-ota -m 0750 /opt/zatch-ota
install -d -o root -g zatch-ota -m 2750 /var/lib/zatch-ota
install -o root -g zatch-ota -m 0640 "$here/server.py" "$here/publish.py" "$secrets/server.crt" "$secrets/server.key" /opt/zatch-ota/
umask 077
printf '%s\n' "$password" > /opt/zatch-ota/display.password
printf 'OTA_BIND=%s\n' "$1" > /opt/zatch-ota/config.env
chown root:zatch-ota /opt/zatch-ota/display.password
chmod 640 /opt/zatch-ota/display.password
install -m 0644 "$here/zatch-ota.service" /etc/systemd/system/zatch-ota.service
systemctl daemon-reload
systemctl enable zatch-ota
systemctl restart zatch-ota
echo "Private OTA endpoint: https://$1:8443/firmware.bin"
