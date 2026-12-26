# Run only on your own development machine. Review the certificate before trusting it.
$ErrorActionPreference="Stop"
$cert=New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=Zatch Local Development" -CertStoreLocation Cert:\CurrentUser\My -KeyAlgorithm RSA -KeyLength 3072 -NotAfter (Get-Date).AddYears(2)
$target=Join-Path $PSScriptRoot "ZatchBridge.cer"
Export-Certificate -Cert $cert -FilePath $target | Out-Null
Write-Host "Signing thumbprint: $($cert.Thumbprint)"
Write-Host "Review and import ONLY this public signing certificate into LocalMachine\TrustedPeople (administrator) before installing."
Write-Host $target
