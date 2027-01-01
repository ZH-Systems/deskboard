# Install only from a trusted Deskboard GitHub Actions artifact.
# No certificate export, certificate trust changes, or force-closing running apps.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$publisher = 'CN=Zatch Local Development'
$name = 'Zatch.CommandCentre.Bridge'
$package = Join-Path $PSScriptRoot 'ZatchBridge-x64.msix'
$stage = $null
try {
    if (-not (Test-Path -LiteralPath $package -PathType Leaf)) {
        throw 'Extract the entire installer ZIP before running Install-ZatchBridge.cmd.'
    }
    # Check the package family, architecture and version before using the local key.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [System.IO.Compression.ZipFile]::OpenRead($package)
    try {
        $entry = $archive.GetEntry('AppxManifest.xml')
        if (-not $entry -or $entry.Length -gt 1048576) { throw 'Invalid MSIX manifest.' }
        $reader = [System.IO.StreamReader]::new($entry.Open())
        try {
            $xml = [System.Xml.XmlDocument]::new()
            $xml.XmlResolver = $null
            $xml.LoadXml($reader.ReadToEnd())
            $identity = $xml.DocumentElement.SelectSingleNode("*[local-name()='Identity']")
            if (-not $identity -or $identity.GetAttribute('Name') -cne $name -or
                $identity.GetAttribute('Publisher') -cne $publisher -or
                $identity.GetAttribute('ProcessorArchitecture') -cne 'x64') {
                throw 'Not the expected Zatch Bridge x64 package.'
            }
            $version = [version]$identity.GetAttribute('Version')
        } finally { $reader.Dispose() }
    } finally { $archive.Dispose() }

    $installed = Get-AppxPackage -Name $name | Where-Object Publisher -CEQ $publisher |
        Sort-Object Version -Descending | Select-Object -First 1
    if ($installed -and [version]$installed.Version -ge $version) {
        if ([version]$installed.Version -gt $version) {
            throw "Version $($installed.Version) is newer than this package ($version). Downgrades are not supported."
        }
        Write-Host "Zatch Bridge $version is already installed."
        Start-Process explorer.exe "shell:AppsFolder\$($installed.PackageFamilyName)!Bridge"
        exit 0
    }

    # Wait for an explicit Exit; don't terminate a potentially active OTA build.
    while (Get-Process -Name ZatchBridge -ErrorAction SilentlyContinue) {
        Write-Host 'Zatch Bridge is still running. Finish any firmware operation, then right-click its tray icon and choose Exit (older builds: close the window).' -ForegroundColor Yellow
        $answer = Read-Host 'Press Enter after exiting, or type Q to cancel'
        if ($answer -eq 'Q') { exit 0 }
    }

    $now = Get-Date
    $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
        Where-Object {
            $_.Subject -ceq $publisher -and $_.HasPrivateKey -and
            $_.NotBefore -le $now -and $_.NotAfter -gt $now -and
            (Test-Path "Cert:\LocalMachine\TrustedPeople\$($_.Thumbprint)")
        } | Sort-Object NotAfter -Descending | Select-Object -First 1
    if (-not $cert) {
        throw 'No valid, already-trusted Zatch code-signing certificate with a private key was found. Run under the Windows account that signed the existing package; see the repository signing instructions if the certificate expired.'
    }

    # Prefer the installed SDK; also support previously extracted SDK BuildTools.
    # Verify the executable is Microsoft-signed before using the private key.
    function Find-SignTool {
        $command = Get-Command signtool.exe -CommandType Application -ErrorAction SilentlyContinue
        if ($command) { $command.Source }
        $sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
        if (Test-Path -LiteralPath $sdk) {
            Get-ChildItem -LiteralPath $sdk -Directory |
                Where-Object Name -Match '^\d+\.\d+\.\d+\.\d+$' |
                Sort-Object { [version]$_.Name } -Descending |
                ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
                Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
        }
        $downloads = Join-Path $env:USERPROFILE 'Downloads'
        if (Test-Path -LiteralPath $downloads) {
            Get-ChildItem -LiteralPath $downloads -Filter signtool.exe -File -Recurse -ErrorAction SilentlyContinue |
                Where-Object FullName -Match '\\x64\\signtool\.exe$' |
                Select-Object -ExpandProperty FullName
        }
    }
    $signTool = Find-SignTool | Select-Object -Unique | Where-Object {
        $signature = Get-AuthenticodeSignature -LiteralPath $_
        $signature.Status -eq 'Valid' -and $signature.SignerCertificate.Subject -match '(?:^|,\s*)O=Microsoft Corporation(?:,|$)'
    } | Select-Object -First 1
    if (-not $signTool) { throw 'No valid Microsoft-signed x64 SignTool found. Install Windows SDK signing tools or locate the extracted SDK BuildTools in Downloads.' }

    # Sign a private temporary copy; the downloaded artifact remains unchanged.
    $stage = Join-Path ([System.IO.Path]::GetTempPath()) ("ZatchBridge-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    $signed = Join-Path $stage 'ZatchBridge-x64.msix'
    Copy-Item -LiteralPath $package -Destination $signed
    Write-Host "Installing Zatch Bridge $version with your existing local certificate..."
    & $signTool sign /sha1 $cert.Thumbprint /fd SHA256 $signed
    if ($LASTEXITCODE -ne 0) { throw "SignTool failed ($LASTEXITCODE)." }
    # AppX deployment verifies the signature, package integrity and certificate trust.
    # No ForceApplicationShutdown, no uninstall and no certificate/policy changes.
    Add-AppxPackage -Path $signed
    $result = Get-AppxPackage -Name $name | Where-Object Publisher -CEQ $publisher |
        Sort-Object Version -Descending | Select-Object -First 1
    if (-not $result -or [version]$result.Version -ne $version) {
        throw 'The expected version was not registered after deployment.'
    }
    Write-Host "Installed Zatch Bridge $($result.Version). Your existing settings are retained." -ForegroundColor Green
    Start-Process explorer.exe "shell:AppsFolder\$($result.PackageFamilyName)!Bridge"
} catch {
    Write-Host $_.Exception.Message -ForegroundColor Red
    exit 1
} finally {
    if ($stage -and (Test-Path -LiteralPath $stage)) {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    }
}
