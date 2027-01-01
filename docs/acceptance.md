# Hardware acceptance checklist

The firmware and MSIX must be verified on the actual hardware and signed-in Windows user. CI compiles only; it cannot validate RGB timing, touch calibration, networking conditions, permission prompts, or third-party notification behavior.

## First install

- [ ] Confirm rear PCB model reads ESP32-S3-Touch-LCD-4.3 (not a different screen size or revision).
- [ ] Back up the factory firmware if needed, using esptool read_flash, before flashing.
- [ ] Start TLS broker on a private LAN interface, not on an Internet-facing interface. Check port 8883.
- [ ] Configure the broker certificate, agent passwords and ESP32 Wi-Fi. Verify valid NTP and TLS.
- [ ] Flash ESP32 and inspect serial logs. Verify display is stable for at least five minutes.
- [ ] Tap every navigation tab; verify all four corners of touch coordinates. Verify individual notification detail and unread state.
- [ ] Tap screen-off, then wake; ensure waking does not activate another action.
- [ ] Confirm device continues to show local interface with disconnected Wi-Fi.
- [ ] Install Windows MSIX, grant notification access, configure broker and CA, and start bridge.
- [ ] Send a synthetic test notification.
- [ ] Send a real Discord mention/DM and Teams message from another account. Confirm the Windows Notification Center contains the toast.
- [ ] With includeMessageBody=false, confirm content is not transmitted. Set true only if acceptable on your organization's workstation.
- [ ] Confirm privacy mode hides title and body in preview and tapping an item reveals it; meeting mode suppresses banners and footer messages; clear inbox removes visible records.
- [ ] Verify broker receives non-retained notices, commands and results.
- [ ] Verify Windows CPU, memory, disk and NVIDIA GPU if available. Verify Linux statistics.
- [ ] Confirm unsupported metric values show --, and unplug broker to test disconnected/stale states.
- [ ] Test non-destructive volume action; then lock PC; verify confirmation behavior and result messages.
- [ ] Attempt unconfigured, expired and retained commands; they must not execute.
- [ ] Run `sudo ./linux/enable-docker-monitoring.sh` on the Linux server, compare Services against `docker ps -a`, and verify stopped and unhealthy containers are distinguished. Confirm that the read-only agent does not offer Docker restart actions.
- [ ] On boot and after 60 seconds without touching the screen, verify Eastern, B.C. and Alberta digital clocks. Tap the clock to return to the previous tab. Verify equally sized, solid numerals on the three emerald-accented rows, including both one- and two-digit hours, clearly visible AM/PM, and different dates around midnight. Confirm clocks do not show fabricated values before NTP sync.
- [ ] Scroll through Services/Inbox while Linux/Windows metrics are received. Verify stable scrolling, correct notification selection, and uninterrupted touch. Check the optional night sleep and OTA confirmation still work.
- [ ] If deliberately using the legacy direct Docker mode, optionally authorize a disposable test container for restart. Never test against a live production service first.
- [ ] Confirm stopping the Windows bridge or Linux agent updates the status indicator. Test reconnect.
- [ ] Update installed MSIX without uninstalling; verify local config and notification consent are intact.
- [ ] Enable Zatch Bridge in Windows Startup apps, sign out/in, confirm bridge reconnects without manual start and new Discord/Teams toasts arrive. Open app from Start twice and verify only one bridge connects. Disable startup and confirm it stays disabled at next sign-in.
- [ ] Install rollback-enabled bootloader via USB once. Publish the identical current binary, tap Settings > Install firmware update, and confirm "Firmware is already current" without reboot.
- [ ] Publish a different locally configured build, tap Install firmware update, verify version changes and broker reconnects. Retry with the same image to test no-op.
- [ ] Stop HTTPS service during transfer; prior firmware must continue running and Settings must show failure. Start service and retry.
- [ ] On a spare device, test a bootable image that cannot connect to MQTT; after two minutes of failed verification, it should rollback. A crash/reset before verification should also trigger rollback. Keep USB recovery available.
- [ ] Confirm an unauthenticated HTTPS request gets 401 and only the exact firmware URL is served. OTA requires physical touchscreen confirmation; it is not MQTT-triggered.

- [ ] After updating the collector, compare CPU/RAM and writable-layer storage for a running and stopped container with Docker CLI. Confirm metrics refresh without resetting scroll and become unavailable when snapshot is stale.
- [ ] Install Bridge 1.2.0.0, apply the updated MQTT ACL, and install firmware 1.3.0 on the touchscreen. Confirm the companion reports the matching verified build.
- [ ] Publish a different configured firmware build from the companion, request install, and confirm only the exact expected ELF boots and is reported verified. Test failed publish, mismatched published image and offline device separately; no automatic retry.
