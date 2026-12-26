param(
  [ValidateSet("x64","arm64")][string]$Architecture="x64",
  [string]$CertificateThumbprint=""
)
$ErrorActionPreference="Stop"
$here=$PSScriptRoot
$windows=Split-Path $here -Parent
$out=Join-Path $windows "out"
$publish=Join-Path $out "package-$Architecture"
if(Test-Path $publish){Remove-Item $publish -Recurse -Force}
New-Item -ItemType Directory -Force $publish | Out-Null
dotnet publish (Join-Path $windows "ZatchBridge\ZatchBridge.csproj") -c Release -r "win-$Architecture" --self-contained true -o $publish
if($LASTEXITCODE){throw "dotnet publish failed"}
[xml]$manifest=Get-Content (Join-Path $here "AppxManifest.xml")
$manifest.Package.Identity.ProcessorArchitecture=$Architecture
$manifest.Save((Join-Path $publish "AppxManifest.xml"))
python (Join-Path $here "make-assets.py") (Join-Path $publish "Assets")
if($LASTEXITCODE){throw "Asset generation failed"}
$sdkBase="${env:ProgramFiles(x86)}\Windows Kits\10\bin"
$sdk=Get-ChildItem $sdkBase -Directory | Where-Object { Test-Path (Join-Path $_.FullName "x64\makeappx.exe") } | Sort-Object {[version]$_.Name} -Descending | Select-Object -First 1
if(-not $sdk){throw "Install the Windows SDK with MakeAppx and SignTool"}
$package=Join-Path $out "ZatchBridge-$Architecture.msix"
& (Join-Path $sdk.FullName "x64\makeappx.exe") pack /d $publish /p $package /o
if($LASTEXITCODE){throw "MSIX packaging failed"}
if($CertificateThumbprint){
  & (Join-Path $sdk.FullName "x64\signtool.exe") sign /sha1 $CertificateThumbprint /fd SHA256 $package
  if($LASTEXITCODE){throw "Signing failed"}
}else{Write-Warning "Package is unsigned. Provide a trusted signing certificate thumbprint to install it."}
Write-Output $package
