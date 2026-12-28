#requires -Version 7.6 -PSEdition Core
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Path,
    [Parameter(Mandatory)][string]$SigningConfig,
    [switch]$ValidateOnly,
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
if ($ValidateOnly -and $VerifyOnly) { throw 'Choose either ValidateOnly or VerifyOnly.' }
$config = Get-Content -LiteralPath $SigningConfig -Raw | ConvertFrom-Json
$CertificateThumbprint = [string]$config.certificateThumbprint
if ($config.certificateThumbprint -isnot [string] -or $CertificateThumbprint -cnotmatch '\A[A-Fa-f0-9]{40}\z') { throw 'Signing configuration requires an exact certificate thumbprint.' }
$TimestampUrl = [uri]$config.timestampUrl
if ($null -ne $config.allowSelfSigned -and $config.allowSelfSigned -isnot [bool]) {
    throw 'allowSelfSigned must be a JSON boolean.'
}
$AllowSelfSigned = $true -eq $config.allowSelfSigned
if ($VerifyOnly) {
    & (Join-Path $PSScriptRoot 'verify-installer-signature.ps1') -Path $Path -CertificateThumbprint $CertificateThumbprint -AllowSelfSigned:$AllowSelfSigned
    return
}
if ($TimestampUrl.Scheme -notin @('https', 'http') -or !$TimestampUrl.Host -or $TimestampUrl.UserInfo) {
    throw 'Provide an HTTP(S) RFC 3161 timestamp URL without credentials.'
}
$certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$CertificateThumbprint" -ErrorAction Stop
$codeSigning = @($certificate.EnhancedKeyUsageList | Where-Object { $_.ObjectId -eq '1.3.6.1.5.5.7.3.3' })
if (!$certificate.HasPrivateKey -or !$codeSigning -or $certificate.NotBefore -gt (Get-Date) -or $certificate.NotAfter -le (Get-Date)) {
    throw 'The selected CurrentUser certificate needs an accessible private key, Code Signing usage, and valid dates.'
}
$compiler = Get-Command signtool.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
$signTool = if ($compiler) { $compiler.Source }
if (!$signTool) {
    $sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $versions = Get-ChildItem -LiteralPath $sdk -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
        Sort-Object { [version]$_.Name } -Descending
    foreach ($version in $versions) {
        $candidate = Join-Path $version.FullName 'x64\signtool.exe'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $signTool = $candidate
            break
        }
    }
}
if (!$signTool) { throw 'Install the Windows SDK signing tools, or put signtool.exe on PATH.' }
$toolSignature = Get-AuthenticodeSignature -LiteralPath $signTool
if ($toolSignature.Status -ne 'Valid' -or $toolSignature.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') {
    throw 'SignTool needs a valid Microsoft Windows SDK signature.'
}
if ($ValidateOnly) {
    Write-Host "Signing configuration found for $($certificate.Subject). No file was signed."
    return
}
$file = (Resolve-Path -LiteralPath $Path -ErrorAction Stop).ProviderPath
if ([IO.Path]::GetExtension($file) -inotmatch '^\.(exe|dll)$') { throw 'This signing script accepts EXE and DLL files only.' }
$signature = Get-AuthenticodeSignature -LiteralPath $file
if ($signature.Status -ne 'NotSigned') {
    throw "Refusing to replace an existing or invalid signature ($($signature.Status)). Rebuild the executable first."
}
& $signTool sign /s My /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl.AbsoluteUri /td SHA256 /d 'Voltura NetOn' /du 'https://voltura.se/' $file
if ($LASTEXITCODE) { throw 'Authenticode signing or timestamping failed.' }
$verified = & (Join-Path $PSScriptRoot 'verify-installer-signature.ps1') -Path $file -CertificateThumbprint $CertificateThumbprint -AllowSelfSigned:$AllowSelfSigned
Write-Host "Signed and verified ($($verified.trust)): $file"

