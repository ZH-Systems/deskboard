# CI exercises actual local certificate discovery and SignTool on a disposable
# copy; package deployment and launching are stubbed (no interactive desktop).
param([Parameter(Mandatory=$true)][string]$ArtifactDirectory)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $ArtifactDirectory).Path
$package=Join-Path $root 'ZatchBridge-x64.msix'
$installer=Join-Path $root 'Install-ZatchBridge.ps1'

Add-Type -AssemblyName System.IO.Compression.FileSystem
$original=(Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash
$zip=[System.IO.Compression.ZipFile]::OpenRead($package)
try {
    if($zip.GetEntry('AppxSignature.p7x')){throw 'Distributable must remain unsigned.'}
    $reader=[System.IO.StreamReader]::new($zip.GetEntry('AppxManifest.xml').Open())
    try{[xml]$manifest=$reader.ReadToEnd()}finally{$reader.Dispose()}
    if(-not $zip.GetEntry('Assets/ZatchTray.ico')){throw 'Tray icon missing from package.'}
}finally{$zip.Dispose()}
$global:ZatchInstallerTestState=@{Expected=[version]$manifest.Package.Identity.Version;Deployed=$false;Launched=$false}
$cert=$null
$public=Join-Path $env:TEMP ("zatch-test-"+[guid]::NewGuid().ToString('N')+'.cer')
try {
    $cert=New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Zatch Local Development' -CertStoreLocation Cert:\CurrentUser\My -KeyAlgorithm RSA -KeyLength 2048 -NotAfter (Get-Date).AddDays(2)
    Export-Certificate -Cert $cert -FilePath $public | Out-Null
    Import-Certificate -FilePath $public -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null

    function Get-AppxPackage {
        param([string]$Name)
        if($global:ZatchInstallerTestState.Deployed){
            [pscustomobject]@{Name=$Name;Publisher='CN=Zatch Local Development';Version=$global:ZatchInstallerTestState.Expected;PackageFamilyName='Zatch.CommandCentre.Bridge_test'}
        } else {
            [pscustomobject]@{Name=$Name;Publisher='CN=Zatch Local Development';Version=[version]'1.0.0.0';PackageFamilyName='Zatch.CommandCentre.Bridge_test'}
        }
    }
    function Add-AppxPackage {
        param([string]$Path)
        if($Path -eq $package){throw 'Installer mutated original artifact.'}
        $signed=[System.IO.Compression.ZipFile]::OpenRead($Path)
        try{if(-not $signed.GetEntry('AppxSignature.p7x')){throw 'Installer did not sign package.'}}
        finally{$signed.Dispose()}
        $global:ZatchInstallerTestState.Deployed=$true
    }
    function Start-Process {
        param($FilePath,$ArgumentList)
        if($FilePath -ne 'explorer.exe' -or $ArgumentList -notlike 'shell:AppsFolder\*!Bridge'){throw 'Unexpected launch target.'}
        $global:ZatchInstallerTestState.Launched=$true
    }
    & $installer
    if($LASTEXITCODE -ne 0 -or -not $global:ZatchInstallerTestState.Deployed -or -not $global:ZatchInstallerTestState.Launched){throw 'Installer did not complete simulated deployment and relaunch.'}
    if((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $original){throw 'Unsigned artifact was modified.'}
    Write-Host 'PASS: real local certificate selection and MSIX signing; simulated upgrade and launch; original artifact unchanged.'
} finally {
    if($cert){
        Remove-Item "Cert:\LocalMachine\TrustedPeople\$($cert.Thumbprint)" -ErrorAction SilentlyContinue
        Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath $public -ErrorAction SilentlyContinue
    Remove-Variable -Name ZatchInstallerTestState -Scope Global -ErrorAction SilentlyContinue
}
