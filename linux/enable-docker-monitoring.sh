#!/usr/bin/env bash
set -euo pipefail
if [ "$EUID" -ne 0 ]; then echo "Run with sudo"; exit 1; fi
cd "$(dirname "$0")"
[[ -f /opt/zatch/config.json && -x /opt/zatch/.venv/bin/python && -x /usr/bin/docker ]] ||
    { echo "Install the existing Zatch Linux agent and Docker first"; exit 1; }
# Do not silently disable existing deliberately configured Docker restart macros.
python3 - <<'PY'
import json
from pathlib import Path
config=json.loads(Path("/opt/zatch/config.json").read_text())
if config.get("docker_enabled") and config.get("docker_restart_allowlist"):
    raise SystemExit("Existing Docker restart macros configured. Keep direct mode or review and remove the allowlist before switching to read-only monitoring.")
PY
install -o root -g zatch -m 0640 agent.py protocol.py docker_snapshot.py docker_visibility.py /opt/zatch/
install -m 0644 zatch-agent.service zatch-docker-snapshot.service zatch-docker-snapshot.timer /etc/systemd/system/
systemctl daemon-reload
systemctl start zatch-docker-snapshot.service
systemctl enable --now zatch-docker-snapshot.timer
python3 - <<'PY'
import json, os, grp, tempfile
from pathlib import Path
config=Path("/opt/zatch/config.json")
data=json.loads(config.read_text())
gid=grp.getgrnam("zatch").gr_gid
backup=config.with_name("config.json.before-docker-monitoring")
if not backup.exists():
    fd=os.open(backup, os.O_WRONLY|os.O_CREAT|os.O_EXCL,0o640)
    with os.fdopen(fd,"wb") as fp:
        os.fchown(fp.fileno(),0,gid)
        fp.write(config.read_bytes())
data["docker_enabled"]=False
data["docker_snapshot_file"]="/run/zatch-docker/containers.json"
fd,name=tempfile.mkstemp(prefix=".config-",dir=config.parent)
try:
    with os.fdopen(fd,"w") as fp:
        os.fchown(fp.fileno(),0,gid)
        os.fchmod(fp.fileno(),0o640)
        json.dump(data,fp,indent=2)
        fp.write("\n")
    os.replace(name,config)
finally:
    Path(name).unlink(missing_ok=True)
PY
systemctl restart zatch-agent
echo "Read-only Docker monitoring enabled. No Docker group membership added to zatch."
systemctl is-active zatch-agent
