# Run in ESP-IDF PowerShell, in your existing configured clone.
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Za-z0-9_][A-Za-z0-9_.-]*@[A-Za-z0-9][A-Za-z0-9.-]*$')][string]$Server,
    [switch]$InitialFlash,
    [switch]$CleanBuild,
    [switch]$BuildOnly,
    [string]$ResultFile,
    [string]$Port="COM6",
    [ValidatePattern('^https://[A-Za-z0-9.-]+:[1-9][0-9]{0,4}/firmware\.bin$')][string]$OtaUrl
)
$ErrorActionPreference="Stop"
if($BuildOnly -and ($InitialFlash -or !$ResultFile)){throw "-BuildOnly requires -ResultFile and cannot be used with -InitialFlash."}
$root=Split-Path $PSScriptRoot -Parent
Push-Location (Join-Path $root "firmware")
try {
    if(!(Test-Path sdkconfig) -or !(Test-Path main/ca.pem)) {
        throw "Existing configured sdkconfig and main/ca.pem are required; do not publish a CI build."
    }
    $config=[IO.File]::ReadAllText((Join-Path (Get-Location).Path "sdkconfig"))
    foreach($key in @("ZATCH_WIFI_SSID","ZATCH_BROKER_HOST","ZATCH_BROKER_PASSWORD")){
        if($config -notmatch ('(?m)^CONFIG_'+$key+'="[^"\r\n]+"\r?$')){
            throw "Missing $key in sdkconfig"
        }
    }
    if($OtaUrl -and !$InitialFlash){
        throw "Changing the endpoint of already-installed firmware requires -InitialFlash once."
    }
    if($InitialFlash){
        if($OtaUrl){
            $uri=[uri]$OtaUrl
            if($uri.Port -lt 1024 -or $uri.Port -gt 65535){throw "Use an unprivileged HTTPS port from 1024 through 65535."}
            # The Linux installer verifies the TLS identity; check Windows TCP reachability too.
            if(!(Test-NetConnection -ComputerName $uri.Host -Port $uri.Port -InformationLevel Quiet)){
                throw "OTA endpoint is unreachable. Check the Linux service, port and LAN firewall before flashing."
            }
            $config=[regex]::Replace($config,'(?m)^(?:# CONFIG_ZATCH_OTA_URL is not set|CONFIG_ZATCH_OTA_URL=.*)\r?\n','')
            $config=$config.TrimEnd()+"`nCONFIG_ZATCH_OTA_URL=`"$OtaUrl`"`n"
        }
        # An existing sdkconfig overrides sdkconfig.defaults. Update only this option,
        # preserving all private Wi-Fi/MQTT settings. Flash the matching bootloader once.
        $config=[regex]::Replace($config,'(?m)^(?:# CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE is not set|CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE=.*)\r?\n','')
        $config=$config.TrimEnd()+"`nCONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE=y`n"
        [IO.File]::WriteAllText((Join-Path (Get-Location).Path "sdkconfig"),$config,[System.Text.UTF8Encoding]::new($false))
    } elseif($config -notmatch '(?m)^CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE=y\r?$'){
        throw "Run with -InitialFlash once to install the rollback-enabled bootloader."
    }
    $expectedVersion=(Get-Content -LiteralPath version.txt -Raw).Trim()
    if($CleanBuild){
        # Only the generated build directory is removed; sdkconfig and CA are preserved.
        idf.py fullclean
        if($LASTEXITCODE -ne 0){throw "Firmware clean failed"}
    }
    idf.py reconfigure
    if($LASTEXITCODE -ne 0){throw "Firmware configuration failed"}
    idf.py build
    if($LASTEXITCODE -ne 0){throw "Firmware build failed"}
    $image=(Resolve-Path build/zatch_command_centre.bin).Path
    $identityJson=python (Join-Path $root "ota/inspect_image.py") $image --expect-version $expectedVersion
    if($LASTEXITCODE -ne 0){throw "Firmware identity validation failed; nothing published"}
    $identity=$identityJson | ConvertFrom-Json
    Write-Host "Built firmware: $($identity.version) | Build: $($identity.build)"
    Write-Host "Source commit: $(git rev-parse --short HEAD)"
    if($InitialFlash){
        idf.py -p $Port flash
        if($LASTEXITCODE -ne 0){throw "USB flash failed"}
    }
    $hash=(Get-FileHash $image -Algorithm SHA256).Hash.ToLowerInvariant()
    if($hash -ne $identity.sha256){throw "Image changed after validation; nothing published"}
    # Password-mode companion handles SSH itself, after the child process exits.
    # ResultFile here means built and validated only, not published.
    if($BuildOnly){
        $identity | ConvertTo-Json -Compress | Set-Content -LiteralPath $ResultFile -Encoding UTF8
        return
    }
    # Images embed private configuration. Keep the SSH staging directory owner-only.
    ssh $Server 'umask 077; mkdir -p "$HOME/deskboard-ota-stage" && chmod 700 "$HOME/deskboard-ota-stage"'
    if($LASTEXITCODE -ne 0){throw "SSH staging setup failed"}
    $file="firmware-$hash.bin"
    scp $image "${Server}:deskboard-ota-stage/$file"
    if($LASTEXITCODE -ne 0){throw "Firmware upload failed"}
    ssh -t $Server "sudo /usr/bin/python3 /opt/zatch-ota/publish.py ~/deskboard-ota-stage/$file $hash && rm -f ~/deskboard-ota-stage/$file"
    if($LASTEXITCODE -ne 0){throw "Server rejected firmware; private staging file retained for inspection"}
    # Verify what the configured, authenticated HTTPS endpoint actually serves.
    python (Join-Path $root "ota/verify_endpoint.py") --sdkconfig sdkconfig --ca main/ca.pem --sha256 $hash
    if($LASTEXITCODE -ne 0){throw "Server accepted firmware, but HTTPS verification failed. Do not install until resolved."}
    # Return the verified identity only after the server accepted the exact image.
    if($ResultFile){
        $identity | ConvertTo-Json -Compress | Set-Content -LiteralPath $ResultFile -Encoding UTF8
    }
    Write-Host "Published firmware: $($identity.version) | Build: $($identity.build)"
    Write-Host "Image SHA256: $hash"
    Write-Host "On Deskboard, open Settings > Install firmware update. After reboot, confirm the version and build in Settings match the values above."
}
finally { Pop-Location }
