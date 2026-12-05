<#
  整一張自簽憑證，俾 GitHub Actions 簽 PRPR 個 sideload package。

  會喺 signing\ 入面出三個檔（signing\ 已經喺 .gitignore，唔會 commit）：
    PRPR-signing.pfx         私鑰，唔好俾人
    PRPR-signing.cer         公鑰，裝 app 嘅電腦要信任佢
    PRPR-signing.pfx.base64  貼去 GitHub secret SIGNING_PFX_BASE64

  用法（喺 repo 根目錄）：
    powershell -ExecutionPolicy Bypass -File scripts\New-SigningCert.ps1
#>
param(
    [string]$Subject = 'CN=PRPR-Sideload',
    [int]$Years = 5
)

$ErrorActionPreference = 'Stop'

$outDir = Join-Path $PSScriptRoot '..\signing'
New-Item -ItemType Directory -Force $outDir | Out-Null
$outDir = (Resolve-Path $outDir).Path

$pfxPath = Join-Path $outDir 'PRPR-signing.pfx'
$cerPath = Join-Path $outDir 'PRPR-signing.cer'
$b64Path = Join-Path $outDir 'PRPR-signing.pfx.base64'

if (Test-Path $pfxPath) {
    throw "$pfxPath 已經存在。如果真係要整過張新嘅，自己刪咗佢先。"
}

$password = Read-Host -AsSecureString '幫張憑證揀個密碼（之後要貼去 SIGNING_PFX_PASSWORD）'

# 1.3.6.1.5.5.7.3.3 = Code Signing；2.5.29.19 = Basic Constraints（唔係 CA）
$cert = New-SelfSignedCertificate `
    -Type Custom `
    -Subject $Subject `
    -FriendlyName 'PRPR sideload signing' `
    -KeyUsage DigitalSignature `
    -KeyExportPolicy Exportable `
    -CertStoreLocation 'Cert:\CurrentUser\My' `
    -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}') `
    -NotAfter (Get-Date).AddYears($Years)

Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $password | Out-Null
Export-Certificate -Cert $cert -FilePath $cerPath | Out-Null
[Convert]::ToBase64String([IO.File]::ReadAllBytes($pfxPath)) | Set-Content $b64Path -Encoding Ascii

# 私鑰已經匯出咗做 PFX，唔使留喺個人憑證庫
Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)"

Write-Host ''
Write-Host "搞掂。Subject: $Subject"
Write-Host "  PFX:    $pfxPath"
Write-Host "  CER:    $cerPath"
Write-Host "  Base64: $b64Path"
Write-Host ''
Write-Host '下一步：喺 GitHub repo 嘅 Settings > Secrets and variables > Actions 加兩個 secret：'
Write-Host '  SIGNING_PFX_BASE64   = PRPR-signing.pfx.base64 嘅內容'
Write-Host '  SIGNING_PFX_PASSWORD = 你頭先揀嘅密碼'
