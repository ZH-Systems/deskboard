# Windows startup and firmware updates

## Windows upgrade (retains local configuration)

1. Close Zatch Bridge. Download the **unsigned-windows-msix** artifact from the latest successful [GitHub Actions run](https://github.com/ZH-Systems/deskboard/actions). Extract it.
2. Sign the new MSIX using the **same existing trusted code-signing certificate**. Run PowerShell as the Windows user that created the certificate:

   ```powershell
   Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
       Where-Object Subject -eq 'CN=Zatch Local Development' |
       Format-Table Thumbprint, NotAfter, HasPrivateKey
   ```

   Use the still-valid thumbprint you trusted previously. Use SignTool from the Windows SDK (or the existing extracted SDK BuildTools used for your original installation).

   ```powershell
   & "C:\path\to\signtool.exe" sign /sha1 YOUR_THUMBPRINT /fd SHA256 "C:\path\to\ZatchBridge-x64.msix"
   if ($LASTEXITCODE -ne 0) { throw "Signing failed" }
   Add-AppxPackage "C:\path\to\ZatchBridge-x64.msix"
   ```

   If rebuilding locally instead, run `windows/packaging/Build-MSIX.ps1 -CertificateThumbprint YOUR_THUMBPRINT`. Do not uninstall the old package: replacing it in place preserves Package Family Name and LocalState. If the private key is missing, use the local certificate creation/trust steps in the README. Never import a signing certificate into the Root store.
3. Open Zatch Bridge. A configured installation connects automatically; open Start > Zatch Bridge again to restore its minimized window. Check the startup setting and notification access. If Windows previously denied notification access or startup, explicitly grant the needed permission. Startup launches only for the signed-in user, not before logon. A user or administrator can disable it from Windows Startup Apps.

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
