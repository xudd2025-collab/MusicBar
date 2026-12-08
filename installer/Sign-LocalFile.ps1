param(
    [Parameter(Mandatory=$true)][string]$Path,
    [Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-fA-F]{40}$')][string]$Thumbprint
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Signing.ps1')
$cert = Get-Item -LiteralPath ("Cert:\CurrentUser\My\" + $Thumbprint)
if ($cert.Subject -ne 'CN=MusicBar Local Development' -or !$cert.HasPrivateKey -or $cert.NotAfter -le (Get-Date)) {
    throw 'Expected the local MusicBar development signing identity.'
}
$file = (Resolve-Path -LiteralPath $Path).Path
$null = Set-AuthenticodeSignature -FilePath $file -Certificate $cert -HashAlgorithm SHA256 -IncludeChain Signer
Assert-MusicBarLocalSignature $file $Thumbprint
