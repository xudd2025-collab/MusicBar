# Windows Authenticode release guard. Never import a private key into the workspace.
function Assert-MusicBarLocalSignature([string]$File, [string]$Thumbprint) {
    $signature = Get-AuthenticodeSignature -LiteralPath $File
    # Windows PowerShell maps CERT_E_UNTRUSTEDROOT to UnknownError. Compare the
    # localized Windows message for that HRESULT to reject other verification errors.
    $untrustedRoot = [ComponentModel.Win32Exception]::new(-2146762487).Message
    $expectedTrustError = $signature.Status -in @('UnknownError','NotTrusted') -and
        $signature.StatusMessage.TrimEnd('.') -eq $untrustedRoot.TrimEnd('.')
    if ($null -eq $signature.SignerCertificate -or $signature.SignerCertificate.Thumbprint -ne $Thumbprint -or
        ($signature.Status -ne 'Valid' -and !$expectedTrustError)) {
        throw "Invalid development signature on $File ($($signature.Status): $($signature.StatusMessage))."
    }
}
function Assert-MusicBarSignature([string]$File, [string]$Publisher) {
    if ([string]::IsNullOrWhiteSpace($Publisher)) { throw 'Missing expected certificate subject (SIGNING_PUBLISHER).' }
    $signature = Get-AuthenticodeSignature -LiteralPath $File
    if ($signature.Status -ne 'Valid' -or -not $signature.TimeStamperCertificate -or
        $signature.SignerCertificate.Subject -ne $Publisher) { throw "Invalid, untimestamped or unexpected signature: $File ($($signature.Status))." }
}
function Get-MusicBarSigningArgs {
    if ($env:SIGNING_THUMBPRINT) {
        if ($env:SIGNING_THUMBPRINT -notmatch '^[a-fA-F0-9]{40}$') { throw 'Invalid signing certificate thumbprint.' }
        $key = @('/sha1', $env:SIGNING_THUMBPRINT)
    } else {
        foreach ($name in 'SIGNING_DLIB','SIGNING_METADATA') {
            $path = [Environment]::GetEnvironmentVariable($name)
            if (-not $path -or -not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $name for Artifact Signing." }
        }
        $key = @('/dlib', (Resolve-Path -LiteralPath $env:SIGNING_DLIB).Path, '/dmdf', (Resolve-Path -LiteralPath $env:SIGNING_METADATA).Path)
    }
    @('sign','/fd','SHA256','/tr','http://timestamp.acs.microsoft.com','/td','SHA256') + $key
}
