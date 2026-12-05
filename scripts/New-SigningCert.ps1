<#
  整一張自簽憑證，俾 GitHub Actions 簽 PRPR 個 sideload package。

  會喺 signing\ 入面出三個檔（signing\ 已經喺 .gitignore，唔會 commit）：
    PRPR-signing.pfx         私鑰，唔好俾人
    PRPR-signing.cer         公鑰，裝 app 嘅電腦要信任佢
    PRPR-signing.pfx.base64  貼去 GitHub secret SIGNING_PFX_BASE64
    PRPR-signing.password.txt  自動產生嘅密碼，貼去 SIGNING_PFX_PASSWORD
                               （用 -PromptPassword 自己輸入密碼就唔會有呢個檔）

  用法（喺 repo 根目錄）：
    powershell -ExecutionPolicy Bypass -File scripts\New-SigningCert.ps1
#>
param(
    [string]$Subject = 'CN=PRPR-Sideload',
    [int]$Years = 5,
    # 加呢個 switch 就自己輸入密碼；預設會自動產生
    [switch]$PromptPassword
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

$pwdPath = Join-Path $outDir 'PRPR-signing.password.txt'

if ($PromptPassword) {
    $password = Read-Host -AsSecureString '幫張憑證揀個密碼（之後要貼去 SIGNING_PFX_PASSWORD）'
} else {
    # 用系統嘅加密亂數產生器出 32 個字元嘅隨機密碼，存落 signing\ 度
    $chars = [char[]]'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789'
    $bytes = New-Object byte[] 32
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($bytes)
    $rng.Dispose()
    $plain = -join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })
    Set-Content $pwdPath $plain -Encoding Ascii -NoNewline
    $password = ConvertTo-SecureString $plain -AsPlainText -Force
    Remove-Variable plain
}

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
if (-not $PromptPassword) { Write-Host "  密碼:   $pwdPath" }
Write-Host ''
Write-Host '下一步：喺 GitHub repo 嘅 Settings > Secrets and variables > Actions 加兩個 secret：'
Write-Host '  SIGNING_PFX_BASE64   = PRPR-signing.pfx.base64 嘅內容'
if ($PromptPassword) {
    Write-Host '  SIGNING_PFX_PASSWORD = 你頭先揀嘅密碼'
} else {
    Write-Host '  SIGNING_PFX_PASSWORD = PRPR-signing.password.txt 嘅內容'
}
Write-Host ''
Write-Host '打開 signing 資料夾...'
Start-Process explorer.exe $outDir
