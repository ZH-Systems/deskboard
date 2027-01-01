#!/usr/bin/env bash
set -euo pipefail
if [ "$EUID" -ne 0 ]; then echo "Run with sudo";exit 1;fi
if [ "$#" -ne 2 ];then echo "Usage: $0 <config.json> <ca.crt>";exit 2;fi
config=$(realpath "$1")
ca=$(realpath "$2")
cd "$(dirname "$0")"
id zatch >/dev/null 2>&1 || useradd --system --home-dir /opt/zatch --shell /usr/sbin/nologin zatch
install -d -o root -g zatch -m 0750 /opt/zatch
install -o root -g zatch -m 0640 agent.py protocol.py docker_snapshot.py docker_visibility.py requirements.txt /opt/zatch/
install -o root -g zatch -m 0640 "$config" /opt/zatch/config.json
install -o root -g zatch -m 0644 "$ca" /opt/zatch/ca.crt
python3 -m venv /opt/zatch/.venv
/opt/zatch/.venv/bin/pip install -r /opt/zatch/requirements.txt
install -m 0644 zatch-agent.service /etc/systemd/system/zatch-agent.service
systemctl daemon-reload
systemctl enable --now zatch-agent
