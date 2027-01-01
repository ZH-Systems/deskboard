# Zatch Command Centre

A local-first desk controller for the Waveshare ESP32-S3-Touch-LCD-4.3 (800×480), Windows 11 workstation and Linux server.

- Live Windows and Linux CPU, RAM, disk, network and optional NVIDIA GPU metrics.
- Linux temperatures, Docker container status, configured HTTP service health checks and explicitly allowlisted restarts.
- Windows toast notification forwarding from Teams and Discord, or other explicitly selected apps.
- Volatile inbox, unread counts, tap-to-read detail, notification banners, preview privacy, meeting mode and test notifications.
- Configurable workstation macro buttons including volume, lock, Teams, Discord and approved local executable launches.
- TLS MQTT with separate accounts and restricted topic ACLs.
- Touch interface, 12-hour world clock idle screen (Eastern, British Columbia, Alberta), stale/offline states, manual screen sleep/wake, optional scheduled night sleep, and approved, authenticated HTTPS OTA with boot rollback.
- HTML simulator for evaluating the original touchscreen design without hardware.

## Architecture

```text
 Windows bridge (.NET 8, WPF + WinRT) ---- TLS MQTT ----\
                                                    Mosquitto ---- TLS MQTT ---- ESP32 (LVGL)
 Linux agent (Python/Linux metrics + Docker) -----------/
```

The Windows bridge is a packaged interactive desktop application, not a system service. Windows must be signed in and the bridge running for compatible toasts to be forwarded. No Discord self-bot, account tokens, Microsoft Graph permission or third-party notification service is used.

## 1. Broker on Linux

Install Docker Engine, Docker Compose v2 and OpenSSL. Choose your server's actual LAN IP and optionally its LAN DNS name; use exactly that name or IP for the agents and touchscreen. Restrict port 8883 to your local trusted network; do not port-forward it.

```bash
cd broker
./bootstrap.sh zatch-server.local 192.168.1.100
docker compose up -d
docker compose logs -f mqtt
```

The bootstrap script creates three independently randomized broker passwords in `broker/secrets/credentials.env`, a private CA, and a matching server certificate. Distribute only `ca.crt` and each component's own username/password. Never share the CA private key, server private key, or credentials between components. The local signing CA authorizes the broker and optionally your own firmware HTTPS server. Certificate renewal must be done before expiration.

## 2. Configure Linux agent

On the Linux machine, install Python 3 and python3-venv. From repository root:

```bash
cp linux/config.example.json linux/config.json
nano linux/config.json
sudo ./linux/install.sh linux/config.json broker/secrets/ca.crt
sudo systemctl status zatch-agent
sudo journalctl -u zatch-agent -f
```

Set broker host, password, and CA path `/opt/zatch/ca.crt`. Docker monitoring is initially disabled. To enable **read-only** inventory (recommended), from the Linux checkout run:

```bash
sudo ./linux/enable-docker-monitoring.sh
```

This installs a fixed systemd collector that only lists local containers every five seconds, writes a root-owned status snapshot readable by the agent, and restarts the existing agent with its configuration preserved. The agent does not receive Docker group membership or Docker socket access. The Windows companion can select from up to 128 container names. Up to 32 containers/health checks are displayed, including exited and unhealthy containers; the collector cannot restart containers. If you deliberately require restart macros, the separate legacy direct Docker mode requires access to the Docker socket, which is effectively root-equivalent. Do not expose the socket to the network. Set a narrow `docker_restart_allowlist` only for containers you explicitly permit the display to restart. The read-only installer refuses to overwrite an active direct-mode restart configuration. The agent never runs arbitrary shell commands from messages.

Optional service probes (including a Uptime Kuma HTTP endpoint or individual local web services) can be configured in `health_checks`, for example `{"id":"kuma","name":"Uptime Kuma","url":"http://127.0.0.1:3001/"}`. The probe reports HTTP reachability, not individual Uptime Kuma monitor states.

## 3. Windows companion

Prerequisites: Windows 10 2004 or newer / Windows 11, .NET 8 SDK, Windows SDK including MakeAppx and SignTool, Python 3. The default development build can be run unpackaged for metrics, macros and synthetic tests, but real notification listener access requires installing the package with the notification capability and granting user consent.

In PowerShell at repo root:

```powershell
dotnet build windows/ZatchBridge/ZatchBridge.csproj -c Release
.\windows\packaging\New-LocalCertificate.ps1
```

Review the certificate and record its emitted thumbprint. In an administrator shell, trust that exact local signing certificate on your own development machine:

```powershell
Import-Certificate -FilePath .\windows\packaging\ZatchBridge.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
```

Then, back in the account used to generate the certificate:

```powershell
.\windows\packaging\Build-MSIX.ps1 -CertificateThumbprint YOUR_THUMBPRINT
Add-AppxPackage .\windows\out\ZatchBridge-x64.msix
```

Open **Zatch Bridge** from Start. Open the settings folder, copy `ca.crt` inside, and edit configuration:

- Set `broker`, `password`, and `caFile`.
- Leave `allowedApps` restricted to Teams and Discord; add Outlook or other apps if desired.
- Set `includeMessageBody: true` only if you want titles and bodies transmitted over your private network. Default forwards app name and generic notice only.
- Optional `requiredKeywords` filters notifications by title or body, useful for approximate mentions or selected channels. It is not a structured Teams/Discord query.
- Configure macros in the same JSON file. Settings reload when the bridge is restarted.

Click **Enable notifications**, accept the Windows access prompt, start the bridge, click Send test and verify the display. Teams and Discord must be configured to surface compatible notifications in Windows Notification Center. App-specific notifications that never reach Windows cannot be forwarded. The initial polling snapshot is discarded to avoid exposing old messages.

**Automatic startup (1.1.0+):** The MSIX registers Zatch Bridge as a Windows startup app, enabled by default unless disabled by the user or policy. A valid existing configuration starts the bridge automatically in the system tray. Previous notification consent is restored without a second prompt. Invalid/missing configuration remains visible for setup; explicit consent is still required the first time. Open Zatch Bridge again from Start to restore the running window rather than creating another MQTT client. Use the in-app startup button or Windows Settings > Apps > Startup to control launch at sign-in. From companion 1.2.2.0, closing or minimizing the window hides it to the notification area without stopping metrics or notification forwarding. Double-click the tray icon (or launch from Start) to reopen it. Right-click the icon and select Exit for a graceful shutdown.

To upgrade, download and extract the latest successful **unsigned-windows-msix** Actions artifact, then run **Install-ZatchBridge.cmd**. The installer finds the existing valid trusted local certificate and Microsoft SignTool, signs a temporary copy, replaces the package in place, and relaunches it. Exit the existing bridge first; no certificate exports or manual signing commands are needed. The package identity stays unchanged, preserving local config and consent. See [upgrade instructions](docs/updates.md).

Example custom macro (an existing local executable; paths in JSON need escaped backslashes):

```json
{"id":"vscode","label":"VS Code","kind":"process","target":"C:\\Users\\Zach\\AppData\\Local\\Programs\\Microsoft VS Code\\Code.exe","arguments":[],"confirm":true}
```

For a PowerShell script use your local absolute PowerShell executable path and fixed arguments such as `["-NoProfile","-File","C:\\Scripts\\your-approved-script.ps1"]`. The bridge never accepts executable paths or arguments from MQTT.

## 4. ESP32 touchscreen

The firmware targets the **Waveshare ESP32-S3-Touch-LCD-4.3** with 16 MB flash, 8 MB octal PSRAM, ST7262 RGB LCD, GT911 touch and CH422G I/O expander. Confirm the exact model on the box/PCB. Other variants may have different timing or pin assignments. Sources: [manufacturer pinout](https://www.waveshare.com/wiki/ESP32-S3-Touch-LCD-4.3), [display reference](https://docs.waveshare.com/ESP32-S3-Touch-LCD-4.3/Instructions-For-Use).

Install ESP-IDF 5.3, 5.4 or 5.5 (CI targets 5.3.3 and 5.5.7), activate the ESP-IDF command environment, and copy the CA PEM file to `firmware/main/ca.pem`. On Windows use ESP-IDF PowerShell and Copy-Item; on Linux use cp. Then:

```bash
cd firmware
idf.py set-target esp32s3
idf.py menuconfig
```

Under **Zatch Command Centre**, configure Wi-Fi SSID/password, broker LAN IP/DNS and display MQTT password. If necessary configure an accessible NTP server. Optionally enable night sleep and select an inactivity interval. The default timezone is Eastern Canada/US (EST/EDT). Save, connect the device's UART Type-C port with a data cable, then:

```bash
idf.py build
idf.py -p COM5 flash monitor
```

Replace COM5 with the correct port, or use /dev/ttyUSB0 on Linux. If flash mode fails, hold BOOT during connection/reset. Use the manufacturer's factory recovery instructions if needed. Credentials are build-time settings and embedded in firmware; don't distribute configured sdkconfig or bin files. Physical attackers with unrestricted flash access may recover credentials; ESP32 secure boot and flash encryption are not enabled by default.

The display opens on the three-clock screen and returns to it after 60 seconds without touch interaction. All three regions use large, solid tabular numerals with separate AM/PM and jade accents on a deep emerald background. Tap anywhere to return to the dashboard; Settings has a World clocks shortcut. Notification banners remain available and optional night sleep still takes precedence. The clock uses Toronto Eastern time (EST/EDT), Vancouver Pacific Time (PCT, UTC−7) and Calgary Alberta Time (ABT, UTC−6), including their permanent-time changes in 2026. The dashboard and inbox use 12-hour AM/PM formatting. First boot must be tested against the acceptance checklist. If the display flickers, check board model and vendor timing before changing pixel clock.

### HTTPS OTA updates

Install the private OTA service on the same Linux server as the MQTT broker, then migrate the device once via USB to the rollback-enabled bootloader. Subsequent builds use `tools/Publish-Firmware.ps1` to compile with your existing local credentials and securely publish the app binary over SSH. Use **Settings > Install firmware update** on the touchscreen. The device downloads over authenticated HTTPS on port 8443, verifies the image, rejects an identical build, and automatically restarts into the inactive slot. If the new application fails to boot/reconnect, the rollback-enabled bootloader can return to the previous valid slot. No public or CI-generated binary should be used with real devices.

See [full installation, updates and recovery](docs/updates.md).

## Simulator

Open `tools/simulator.html` in a browser. This is an offline prototype with synthetic data and simulated events, not an alternative MQTT client.

## Security and scope

All apps communicate on a private network with authenticated TLS. The three broker accounts have specific publish/subscribe permissions. The ESP32 accepts only known agent topics and displays only bounded payloads and lists. Agents reject retained, expired, duplicate-in-process and unauthorized commands. The display requires confirmation for actions marked dangerous in local config; this is a UI safeguard, not a substitute for protecting the display's MQTT credentials. Avoid granting access to production-critical controls.

Notification body forwarding defaults off. A notification is only received from compatible Windows toasts while capture is active. Notifications and commands are not retained on the broker, inbox storage is RAM only, and no third-party token is collected. Consult your employer's data policy before transmitting workplace message content even over your local network.

See [protocol](docs/protocol.md) and [hardware acceptance](docs/acceptance.md).

## Verification

```bash
python3 -m unittest discover -s linux/tests -v
python3 -m unittest discover -s ota/tests -v
python3 -m compileall -q linux ota
bash -n broker/bootstrap.sh linux/install.sh ota/install.sh
```

GitHub Actions builds Linux, ESP-IDF firmware and Windows/MSIX. Actual display boot/touch, real notification capture, and MQTT end-to-end require the target devices and configured credentials.

## Current boundaries

The core command-centre features are implemented in source. Deployment dashboard, calendar/weather, persistent profiles, remote notification dismissal/replies, and standalone Discord bot or Microsoft Graph ingestion are not part of this first hardware build. Add those separately after hardware acceptance. 

### Select Docker containers to display

Zatch Bridge 1.2.4.0 adds a **Docker containers** window with a searchable list,
automatic mode and individual checkboxes. Preferences are saved on the Linux
agent, so they persist across bridge and server restarts and apply to the
existing Services tab without changing firmware. The display has 32 service
slots (health checks are reserved first); the selectable Docker inventory is
bounded to 128 names. Selected names remain selected through container
recreation. Empty custom selection hides every Docker row, and automatic mode
includes newly created containers up to the display cap. No Docker action,
restart, socket access or service monitoring permission is granted by this feature.

For an existing read-only collector, update the Linux agent and broker ACL using
the [upgrade instructions](docs/updates.md#docker-container-visibility), then
install the 1.2.4.0 or newer Windows artifact.

### Firmware control from Windows and container statistics

Zatch Bridge 1.2.3.0 adds optional one-entry SSH/sudo password authentication (operation-only, never saved) and exact HTTPS image verification. The first migration from 1.2.0 still requires a touchscreen update; see [OTA troubleshooting](docs/updates.md).

Firmware 1.3.0-emerald and Zatch Bridge MSIX 1.2.0.0 add **Firmware updates**
with local build/publish/install and verified-running-build tracking. Follow
[the one-time migration steps](docs/updates.md#windows-companion-firmware-updates-1200)
to update the broker ACL and collector. After the initial touchscreen OTA,
future installations can be requested directly from the companion; existing
SSH/sudo prompts remain interactive.

The Services tab displays per-container CPU (can exceed 100% on multiple cores),
RAM used/limit/percent and writable-layer storage. Storage excludes named
volumes, bind mounts and shared image layers. Missing or stale measurements
are shown as unavailable. Docker access remains confined to the read-only
Linux snapshot collector.
