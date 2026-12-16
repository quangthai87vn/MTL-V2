#requires -Version 7.4
# Validate in memory by default. Export only to a new directory on an isolated recovery machine.
param(
    [Parameter(Mandatory)][string]$Archive,
    [string]$PrivateKey = "$env:LOCALAPPDATA\MTL.V2\Recovery\intake-recovery.pem",
    [string]$ExportDirectory
)
$ErrorActionPreference = 'Stop'
function ConvertFrom-MtlBase64Url([string]$Value) {
    $value = $Value.Replace('-', '+').Replace('_', '/')
    return ,([Convert]::FromBase64String($value.PadRight([math]::Ceiling($value.Length / 4) * 4, '=')))
}
$parts = [IO.File]::ReadAllText($Archive).Trim().Split('.')
if ($parts.Length -ne 5 -or [Text.Encoding]::ASCII.GetString((ConvertFrom-MtlBase64Url $parts[0])) -cne '{"alg":"RSA-OAEP-256","enc":"A256GCM"}') {
    throw 'Unexpected JWE header'
}
$rsa = [Security.Cryptography.RSA]::Create()
try {
    $rsa.ImportFromPem([IO.File]::ReadAllText($PrivateKey))
    $key = $rsa.Decrypt((ConvertFrom-MtlBase64Url $parts[1]), [Security.Cryptography.RSAEncryptionPadding]::OaepSHA256)
    $aes = [Security.Cryptography.AesGcm]::new($key, 16)
    $cipher = ConvertFrom-MtlBase64Url $parts[3]
    $plain = [byte[]]::new($cipher.Length)
    $aes.Decrypt((ConvertFrom-MtlBase64Url $parts[2]), $cipher, (ConvertFrom-MtlBase64Url $parts[4]), $plain, [Text.Encoding]::ASCII.GetBytes($parts[0]))
    $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($plain))
    if ($digest -ne [IO.Path]::GetFileNameWithoutExtension($Archive)) { throw 'Snapshot mismatch' }
    $files = [Text.Encoding]::ASCII.GetString($plain) | ConvertFrom-Json -AsHashtable
    if (-not ($files.Keys -like 'key-*.xml')) { throw 'Missing keys' }
    foreach ($name in $files.Keys) {
        if ($name -notmatch '^[\w.-]+\.xml$') { throw 'Invalid file name' }
        $xml = [System.Xml.XmlDocument]::new()
        $xml.XmlResolver = $null
        $xml.LoadXml([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($files[$name])).TrimStart([char]0xFEFF))
        if ($xml.DocumentElement.Name -notin 'key','revocation') { throw 'Invalid document' }
    }
    if ($ExportDirectory) {
        if (-not [IO.Path]::IsPathFullyQualified($ExportDirectory) -or (Test-Path -LiteralPath $ExportDirectory)) { throw 'Choose a new absolute directory on protected storage' }
        $target = New-Item -ItemType Directory -Path $ExportDirectory
        foreach ($name in $files.Keys) {
            [IO.File]::WriteAllBytes((Join-Path $target.FullName $name), [Convert]::FromBase64String($files[$name]))
        }
    }
    Write-Output "Authenticated archive, verified $($files.Count) XML file(s)."
} finally {
    $rsa.Dispose()
    if ($aes) { $aes.Dispose() }
    if ($plain) { [Array]::Clear($plain) }
    if ($key) { [Array]::Clear($key) }
}
