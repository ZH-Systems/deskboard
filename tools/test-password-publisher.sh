#!/usr/bin/env bash
# Disposable GitHub-hosted Linux runner integration test only.
set -euo pipefail
[[ "${GITHUB_ACTIONS:-}" == true && "${RUNNER_ENVIRONMENT:-}" == github-hosted ]] || { echo "Requires a disposable GitHub-hosted runner"; exit 2; }
[[ ! -e /opt/zatch-ota && ! -e /var/lib/zatch-ota && ! -e /etc/sudoers.d/zatchci-test ]] || { echo "Refusing to modify existing OTA installation"; exit 2; }
if id zatchci >/dev/null 2>&1; then echo "Refusing to modify existing account"; exit 2; fi
root=$(cd "$(dirname "$0")/.." && pwd)
work=$(mktemp -d)
chmod 755 "$work"
export ZATCH_CI_TEST_PASSWORD='CI-only-!$quotes'"'"'-test'
cleanup(){
    if [[ -f "$work/sshd.pid" ]]; then sudo kill "$(cat "$work/sshd.pid")" 2>/dev/null || true; fi
    sudo rm -f /etc/sudoers.d/zatchci-test
    sudo userdel -r zatchci >/dev/null 2>&1 || true
    sudo rm -rf /opt/zatch-ota /var/lib/zatch-ota
    rm -rf "$work"
}
trap cleanup EXIT
sudo useradd -m -s /bin/bash zatchci
printf 'zatchci:%s\n' "$ZATCH_CI_TEST_PASSWORD" | sudo chpasswd
sudo install -d -m 0750 /opt/zatch-ota /var/lib/zatch-ota
sudo install -m 0644 "$root/ota/publish.py" /opt/zatch-ota/publish.py
printf 'zatchci ALL=(root) /usr/bin/python3 /opt/zatch-ota/publish.py *\n' | sudo tee /etc/sudoers.d/zatchci-test >/dev/null
sudo chmod 440 /etc/sudoers.d/zatchci-test
sudo visudo -cf /etc/sudoers.d/zatchci-test
sudo install -d -m 0755 /run/sshd
ssh-keygen -q -t ed25519 -N '' -f "$work/key"
cat > "$work/sshd.conf" <<CONF
Port 22222
ListenAddress 127.0.0.1
HostKey $work/key
PidFile $work/sshd.pid
PasswordAuthentication yes
KbdInteractiveAuthentication no
UsePAM yes
PermitRootLogin no
AllowUsers zatchci
CONF
sudo /usr/sbin/sshd -f "$work/sshd.conf" -E "$work/sshd.log"
python - "$root" "$work/image.bin" <<'PY'
import sys
from pathlib import Path
sys.path.insert(0, str(Path(sys.argv[1])/"ota"/"tests"))
from test_ota import image_bytes
Path(sys.argv[2]).write_bytes(image_bytes())
PY
dotnet run --project "$root/windows/tests/PasswordPublisherTests/PasswordPublisherTests.csproj" -c Release -- "$work/image.bin" "$work/key.pub" 22222
sudo cmp "$work/image.bin" /var/lib/zatch-ota/firmware.bin
[[ $(sudo stat -c '%a' /var/lib/zatch-ota/firmware.bin) == 640 ]]
echo "PASS: exact atomically published firmware"
