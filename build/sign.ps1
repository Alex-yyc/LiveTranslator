param([switch]$Initialize, [string]$Folder, [string]$Verify)
$ErrorActionPreference = 'Stop'
# Only the public key belongs in source control. The private key stays in Windows CNG.
$name = 'LiveTranslator-Alex-yyc-Release-v1'
$publicFile = Join-Path $PSScriptRoot '../src/Update/ReleaseKey.cs'
if (![Security.Cryptography.CngKey]::Exists($name)) {
    if (!$Initialize -or (Test-Path -LiteralPath $publicFile)) {
        throw 'No matching signing key in this Windows profile. Use the original release account.'
    }
    $options = [Security.Cryptography.CngKeyCreationParameters]::new()
    $options.KeyUsage = [Security.Cryptography.CngKeyUsages]::Signing
    $options.ExportPolicy = [Security.Cryptography.CngExportPolicies]::None
    $options.Parameters.Add([Security.Cryptography.CngProperty]::new('Length',[BitConverter]::GetBytes([int]3072),0))
    $key = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::Rsa,$name,$options)
} else { $key = [Security.Cryptography.CngKey]::Open($name) }

$rsa = [Security.Cryptography.RSACng]::new($key)
try {
    $pub = [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo())
    $src = 'namespace LiveTranslator.Updates;' + [char]10 + 'internal static class ReleaseKey { internal const string Public = "' + $pub + '"; }' + [char]10
    if ($Initialize -and !(Test-Path -LiteralPath $publicFile)) {
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($publicFile))
        [IO.File]::WriteAllText($publicFile,$src)
    }
    if ([IO.File]::ReadAllText($publicFile).Replace([string][char]13,'') -ne $src) { throw 'Release public key mismatch' }
    if ($Verify) {
        $file = (Resolve-Path -LiteralPath $Verify).Path
        $sig = [IO.File]::ReadAllBytes([IO.Path]::ChangeExtension($file,'.sig'))
        if (!$rsa.VerifyData([IO.File]::ReadAllBytes($file),$sig,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)) {
            throw 'Invalid previous manifest'
        }
    }
    if ($Folder) {
        $dest = (Resolve-Path -LiteralPath $Folder).Path
        $data = [IO.File]::ReadAllBytes((Join-Path $dest 'manifest.json'))
        $hash = [Security.Cryptography.HashAlgorithmName]::SHA256
        $padding = [Security.Cryptography.RSASignaturePadding]::Pkcs1
        $sig = $rsa.SignData($data,$hash,$padding)
        if (!$rsa.VerifyData($data,$sig,$hash,$padding)) {throw 'Manifest verification failed'}
        [IO.File]::WriteAllBytes((Join-Path $dest 'manifest.sig'),$sig)
    }
    Write-Output "Release key ready, RSA $($rsa.KeySize) / SHA-256."
} finally { $rsa.Dispose(); $key.Dispose() }
