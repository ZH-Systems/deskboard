# Run in ESP-IDF PowerShell, in your existing configured clone.
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Za-z0-9_.-]+@[A-Za-z0-9.-]+$')][string]$Server,
    [switch]$InitialFlash,
    [string]$Port="COM6"
)
$ErrorActionPreference="Stop"
$root=Split-Path $PSScriptRoot -Parent
Push-Location (Join-Path $root "firmware")
try {
    if(!(Test-Path sdkconfig) -or !(Test-Path main/ca.pem)) {
        throw "Existing configured sdkconfig and main/ca.pem are required; do not publish a CI build."
    }
    $config=Get-Content sdkconfig -Raw
    foreach($key in @("ZATCH_WIFI_SSID","ZATCH_BROKER_HOST","ZATCH_BROKER_PASSWORD")){
        if($config -notmatch ('(?m)^CONFIG_'+$key+'="[^"\r\n]+"\r?$')){
            throw "Missing $key in sdkconfig"
        }
    }
    if($InitialFlash){
        # An existing sdkconfig overrides sdkconfig.defaults. Update only this option,
        # preserving all private Wi-Fi/MQTT settings. Flash the matching bootloader once.
        $config=[regex]::Replace($config,'(?m)^(?:# CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE is not set|CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE=.*)\r?\n','')
        $config=$config.TrimEnd()+"`nCONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE=y`n"
        [IO.File]::WriteAllText((Join-Path (Get-Location).Path "sdkconfig"),$config,[System.Text.UTF8Encoding]::new($false))
    } elseif($config -notmatch '(?m)^CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE=y\r?$'){
        throw "Run with -InitialFlash once to install the rollback-enabled bootloader."
    }
    idf.py build
    if($LASTEXITCODE -ne 0){throw "Firmware build failed"}
    $image=(Resolve-Path build/zatch_command_centre.bin).Path
    if($InitialFlash){
        idf.py -p $Port flash
        if($LASTEXITCODE -ne 0){throw "USB flash failed"}
    }
    $hash=(Get-FileHash $image -Algorithm SHA256).Hash.ToLowerInvariant()
    # Images embed private configuration. Keep the SSH staging directory owner-only.
    ssh $Server 'umask 077; mkdir -p "$HOME/deskboard-ota-stage" && chmod 700 "$HOME/deskboard-ota-stage"'
    if($LASTEXITCODE -ne 0){throw "SSH staging setup failed"}
    $file="firmware-$hash.bin"
    scp $image "${Server}:deskboard-ota-stage/$file"
    if($LASTEXITCODE -ne 0){throw "Firmware upload failed"}
    ssh -t $Server "sudo /usr/bin/python3 /opt/zatch-ota/publish.py ~/deskboard-ota-stage/$file $hash && rm -f ~/deskboard-ota-stage/$file"
    if($LASTEXITCODE -ne 0){throw "Server rejected firmware; private staging file retained for inspection"}
    Write-Host "Published $hash. On Deskboard, open Settings > Install firmware update."
}
finally { Pop-Location }
