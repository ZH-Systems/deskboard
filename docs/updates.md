# Windows startup and firmware updates

## Windows upgrade (retains local configuration)

### One-click local installation (1.2.2.0+)

1. Finish any firmware operation. Exit the running bridge: right-click its system tray icon and choose **Exit** (on older versions, close the window).
2. Download the **unsigned-windows-msix** ZIP from the latest successful [GitHub Actions run](https://github.com/ZH-Systems/deskboard/actions). Extract the entire ZIP.
3. Double-click **Install-ZatchBridge.cmd**. It uses the MSIX beside it and automatically finds a matching valid code-signing certificate with a private key in the current user's certificate store and an already-trusted public certificate in LocalMachine Trusted People. It finds Microsoft-signed SignTool in the installed SDK, PATH or previously extracted x64 SDK BuildTools in Downloads. It signs a temporary package copy, installs the newer version and launches it.

Use only installer bundles from the trusted Deskboard repository/Actions run. The local signature establishes trust on your PC; it is not an independent GitHub publisher signature. No private key is uploaded, no certificates are installed, no global policy is changed, and the original artifact is unchanged. The launcher uses process-scoped PowerShell execution policy for the bundled installer script only. The update does not uninstall the package, so Package Family Name and LocalState remain unchanged. An expired/missing certificate or unavailable SignTool requires the original one-time setup again; the script will not weaken Windows signature checks. If the bridge is running, it waits for you to exit, rather than forcibly interrupting OTA activity.

When configured, the bridge starts in the system tray. Double-click its icon in the notification area (possibly under the hidden-icons arrow) or open Zatch Bridge from Start to restore the window. Close or minimize to keep metrics, notifications and MQTT connected. Right-click the tray icon and select **Exit** to stop the bridge completely. An open firmware dialog must be closed before exit, and it cannot be closed during an active update. The existing StartupTask option still controls launch at Windows sign-in.

### Manual fallback

If using an older Actions artifact or a locally built package, use the same existing trusted code-signing certificate:

```powershell
Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object Subject -eq 'CN=Zatch Local Development' |
    Format-Table Thumbprint, NotAfter, HasPrivateKey
```

With SignTool from the Windows SDK:

```powershell
& "C:\path\to\signtool.exe" sign /sha1 YOUR_THUMBPRINT /fd SHA256 "C:\path\to\ZatchBridge-x64.msix"
if ($LASTEXITCODE -ne 0) { throw "Signing failed" }
Add-AppxPackage "C:\path\to\ZatchBridge-x64.msix"
```

Do not uninstall the existing app before an upgrade. If rebuilding locally,
`windows/packaging/Build-MSIX.ps1 -CertificateThumbprint YOUR_THUMBPRINT` can sign during packaging. If the private key is missing, follow the local certificate creation/trust steps in the README; never import a signing certificate into the Root store.

## Docker container visibility (1.2.4.0+)

This feature filters the Linux services data **before** it reaches the display,
so it works with the existing firmware. Container CPU/RAM/writable-layer stats
still require firmware 1.3.0 or newer. The filter controls visibility only, not
Docker lifecycle or resource collection.

On the existing Linux server with read-only Docker monitoring enabled:

```bash
cd ~/deskboard
git pull --ff-only
sudo ./linux/enable-docker-monitoring.sh
cd broker
docker compose up -d --force-recreate mqtt
```

This upgrades only the Zatch collector/agent and applies three narrow new MQTT
topics to the existing broker. Do not rerun broker bootstrap; certificates and
credentials remain unchanged. The existing MQTT service is briefly restarted,
not the monitored Docker containers.

Install the 1.2.4.0 or newer Windows artifact using the bundled
`Install-ZatchBridge.cmd`. In the running companion, open **Docker containers**.
Choose **Show selected containers only**, tick the containers to display
(search is optional), and click **Apply to Deskboard**. The dialog confirms
after the Linux agent saves the selection. Services refresh on the next poll.
Select **Automatically show all containers** and apply to restore the default.
An empty selected list hides all Docker rows but leaves configured HTTP health
checks. Refresh list loads the current inventory and saved preferences.

The full selectable inventory is bounded to 128 names; at most 32 total
services are sent to the ESP32, including reserved slots for health checks.
Saved names survive container recreation with the same name, including temporarily
missing containers. Long container names use stable shortened labels to match
the display bound. The unprivileged agent writes
`/var/lib/zatch/docker-visibility.json` atomically in its systemd state directory.
The collector retains the same fixed read-only Docker commands.

## Windows companion firmware updates (1.2.0.0+)

For the one-time migration from earlier firmware, update the existing Linux clone,
restart only the broker container to apply the new topic ACL, and refresh the
read-only Docker collector if enabled:

```bash
cd ~/deskboard
git pull --ff-only
sudo ./linux/enable-docker-monitoring.sh
cd broker
docker compose up -d --force-recreate mqtt
```

Do not rerun broker bootstrap or change certificates/credentials. The broker
restart briefly disconnects clients; they reconnect automatically. The HTTPS
OTA server and URL are unchanged.

Install the new Windows MSIX in place with the same existing signing certificate
(see above). Open **Firmware updates** in Zatch Bridge. Enter the existing
configured firmware clone (e.g. `C:\Dev\deskboard`), ESP-IDF framework directory
containing export.ps1, tools directory if needed, and SSH target (e.g.
`zach@192.168.68.66`). The companion remembers these paths, not SSH or sudo passwords.

Companion 1.2.1.0 and newer select an existing Python virtual environment for the
chosen ESP-IDF major/minor release before running export.ps1. Leave **ESP-IDF
Python environment** blank to auto-detect a single installed compatible environment.
If there are multiple compatible environments, run `$env:IDF_PYTHON_ENV_PATH`
in the previously working ESP-IDF PowerShell and enter that directory in the
companion (not the python.exe file). This avoids picking the global system
Python version, and does not install Python or change global environment variables.

Companion 1.2.3.0+ offers an optional masked **Server password** field. Enter
the Linux login password once when SSH password authentication and sudo use the
same password. The password is used in memory for the current operation only;
it is not written to ota-settings.json, a command line, environment variables,
logs, the build console or the firmware. The UI clears it when starting the
operation. SSH.NET uses a single host-verified SSH connection for upload and
sudo authentication. No sudo policy or server permissions are changed. Leave
the field blank for native interactive OpenSSH (SSH keys, different sudo password,
MFA, custom SSH configuration).

The bridge uses matching keys in the current user's OpenSSH known_hosts files
through ssh-keygen. If no matching trusted key exists, verify the host key
directly on the Linux server, for example:
```bash
sudo ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub
```
Copy only the `SHA256:...` fingerprint into **SSH host fingerprint**. Never
accept a changed key solely because a remote connection presented it.

Select **Build, publish & install**. The visible PowerShell console initializes
the existing ESP-IDF installation, fast-forward pulls the configured clone,
and builds with its existing private CA/sdkconfig. With password mode enabled,
it returns the validated build identity to the companion, which uploads and
publishes using the same root-owned server validator. With password mode blank,
publication happens in the original interactive console. Both paths verify the
full image SHA256 downloaded from the HTTPS endpoint configured in sdkconfig
using the display credential and pinned CA before recording publication success.
This is a Windows-to-server check, not proof that the older display has installed
the image. Complete any unrelated Git authentication prompts in the build console.
The firmware is not built in public CI for deployment. When moving from firmware
older than 1.3.0, the companion cannot receive a device heartbeat yet: install
the published image once using Settings on the touchscreen. No USB flash is needed
for that migration if the old updater and its HTTPS endpoint are working.
If the display remains on 1.2.0, check the published version and build on Linux:
```bash
cd ~/deskboard
git pull --ff-only
sudo python3 ota/inspect_image.py /var/lib/zatch-ota/firmware.bin
sudo journalctl -u zatch-ota -n 30 --no-pager
```
Compare the served build with the companion's last published build. If the
device downloaded the correct image but reverted, inspect the ESP-IDF serial
boot log for validation or MQTT rollback errors. Do not disable rollback.
After the device reports firmware 1.3.0 or newer, subsequent updates can be
requested entirely from Windows. **Build & publish only** and **Install last
published** are also available. Do not replace the server image while an install
is in progress. If publication or installation fails, the dialog explains the
failure; automatic retries are intentionally disabled.

The companion matches the firmware's full ELF SHA256 against the publisher's
validated image identity and waits for the device's authenticated, verified
running-build report. A broker acknowledgment or successful download is not
treated as successful installation. Existing TLS and rollback protections
remain. The Windows MQTT credential now authorizes only this dedicated OTA
request in addition to its existing permissions; keep it private.

## One-time OTA setup

The previous firmware has two app slots but does not enable rollback or automatically select an HTTPS server. **One final USB flash is required for the matching bootloader and new updater.** Leave your existing private CA and sdkconfig in place.

On the Linux server (replace the IP with the same private IP used for your broker):

```bash
cd ~/deskboard
git pull --ff-only
sudo ./ota/install.sh 192.168.68.66
sudo systemctl status zatch-ota --no-pager
```

This installs an unprivileged systemd service on the selected LAN address at port 8443 by default. To use a different unused private HTTPS port (for example, if Docker already owns 8443), run `sudo ./ota/install.sh 192.168.68.66 18443`. The installer checks for port conflicts before starting, verifies the TLS endpoint, and limits restart attempts. It copies only the broker server certificate/key and display password to a root-owned, restricted directory, never the CA signing key or other broker credentials. Use the same certificate identity on both MQTT and HTTPS. If a host firewall is enabled, permit the chosen HTTPS TCP port only from the display's trusted LAN/subnet; never port-forward it. If IP/credentials/certificates change later, rerun the install script with the corresponding new values.

In **ESP-IDF PowerShell** on your existing configured Windows clone (change COM6 if needed):

```powershell
cd C:\Dev\deskboard
git pull --ff-only
.\tools\Publish-Firmware.ps1 -Server zach@192.168.68.66 -InitialFlash -Port COM6
```

The script preserves local Wi-Fi/MQTT settings, enables the ESP-IDF rollback option in the existing ignored sdkconfig, builds and performs a normal USB flash, then publishes the same binary securely over SSH. It will ask for your Linux sudo password as needed. If you previously set a custom OTA URL in menuconfig, clear it to use the default `https://<broker host>:8443/firmware.bin` or set the correct private HTTPS URL before building. For a non-default port, use `.\tools\Publish-Firmware.ps1 -Server zach@192.168.68.66 -InitialFlash -Port COM6 -OtaUrl https://192.168.68.66:18443/firmware.bin` instead. The Linux installer checks the HTTPS endpoint using your existing CA; the PowerShell script checks TCP reachability and saves the override in the local sdkconfig, retaining it for subsequent builds. The already-flashed firmware cannot discover a moved server, so a one-time USB flash is necessary when the existing port is unavailable. If no existing sdkconfig or CA is present, configure them following the README instead of using a CI build.

On the board, confirm broker reconnects. Select **Settings > Install firmware update > Update**. When the same binary is published, Settings should report that the firmware is already current without restarting.

## Every subsequent update

No USB cable or serial port needed. From ESP-IDF PowerShell:

```powershell
cd C:\Dev\deskboard
git pull --ff-only
.\tools\Publish-Firmware.ps1 -Server zach@192.168.68.66
```

The script reconfigures and builds the app binary with existing configuration, checks its embedded firmware version against `firmware/version.txt`, prints the 12-character app ELF build ID, computes its SHA256, creates a private SSH staging directory, uploads the app and atomically publishes it only if the header, project, chip, slot size, image integrity digest and transmitted SHA256 are valid. No compiled image or private CA is pushed to GitHub. CI uses disposable credentials/CA and is only a build/test mechanism. Review source before building; do not publish arbitrary binaries.

Then tap **Settings > Install firmware update > Update**. Keep the device powered. It displays download/verification status, reboots after the complete image passes ESP-IDF validation, and reports its running version, ELF build ID and slot in Settings. Compare the displayed version and build with the publisher output. If the image ELF hash is identical to the running build, it reports already current. There is deliberately no background install: a user approves each installation. Owner-approved older builds can also be published intentionally.

### If the display still looks like an earlier release

The firmware shown in Settings must match the publisher's version and 12-character build ID. For example, the emerald redesign reports `1.2.0-emerald`. If an older image is still running, first confirm the Windows clone is current and publish with a clean rebuild:

```powershell
cd C:\Dev\deskboard
git pull --ff-only
.\tools\Publish-Firmware.ps1 -Server zach@192.168.68.66 -CleanBuild
```

This preserves the ignored `sdkconfig` and private CA, does not flash over USB, and refuses to publish an image with the wrong embedded release version. To independently inspect the published server image after pulling the same repository revision on Linux:

```bash
cd ~/deskboard
git pull --ff-only
sudo python3 ota/inspect_image.py /var/lib/zatch-ota/firmware.bin
```

Compare the reported version, build and full image SHA256 with the Windows publisher, then install the update. If it is still not the running build after reboot and two minutes, read the serial monitor (`idf.py -p COM6 monitor` from the firmware directory; exit with Ctrl+]) and look for the boot partition, image version, OTA errors or rollback messages. Do not disable rollback or erase the flash to diagnose an old version.

### Recovery and security

- The update server serves only `/firmware.bin`, with HTTP Basic authentication over TLS using the display's existing MQTT credential. No unencrypted HTTP, directory browsing, arbitrary uploads or redirects. The app binary embeds private Wi-Fi/MQTT config, so the server and staging files must remain private.
- The running slot is not overwritten. Interrupted downloads leave the current slot bootable. The matching rollback-enabled bootloader will revert an unverified boot to the prior valid slot after a reset. After UI initialization, the new firmware has two minutes to make an authenticated MQTT connection and confirm itself. A local broker outage during this interval can also cause rollback. If the previous slot is absent or invalid, USB recovery may still be required; test rollback on spare hardware before relying on it.
- TLS plus image integrity validation is **not hardware secure boot or a firmware signature**. Only locally reviewed builds should be published. A compromised broker CA, update server or trusted publishing workstation can defeat this trust model. Keep the CA signing key private. Secure boot/flash encryption are not enabled by this migration.
- If an update fails, inspect the server with `sudo journalctl -u zatch-ota -n 50 --no-pager` and verify the port from Windows with `Test-NetConnection 192.168.68.66 -Port 8443`. Use the chosen port if different from 8443. The service returns 404 to an authenticated request until a firmware is published; unauthenticated requests return 401. If the board fails after a successful update, let the rollback complete or power-cycle once; USB flash remains available for recovery.
