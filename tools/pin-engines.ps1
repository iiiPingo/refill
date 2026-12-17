# Fills in the SHA-256 fingerprints of the converter's engine downloads (src/Convert/Engines.cs).
# Refill refuses to install a pack whose fingerprint is empty, so run this once on a PC that can reach the
# download sites, check the printed list, then build. Run from the repo folder:
#   powershell -ExecutionPolicy Bypass -File tools\pin-engines.ps1
# Only empty fingerprints are filled; a pin that's already there is checked and reported if it no longer matches.
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$file = Join-Path $PSScriptRoot '..\src\Convert\Engines.cs'
$text = [IO.File]::ReadAllText($file)
$tmp = Join-Path $env:TEMP ('refill-pins-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $tmp | Out-Null
$rx = [regex]'(Url2?) = "(https://[^"]+)", (Sha256|Sha2562) = "([0-9a-f]*)"'
try {
    $out = $rx.Replace($text, {
        param($m)
        $url = $m.Groups[2].Value; $pin = $m.Groups[4].Value
        $dest = Join-Path $tmp ([IO.Path]::GetFileName(([Uri]$url).AbsolutePath))
        Write-Host "Downloading $url"
        Invoke-WebRequest -Uri $url -OutFile $dest -UseBasicParsing
        $hash = (Get-FileHash -Algorithm SHA256 -Path $dest).Hash.ToLowerInvariant()
        Remove-Item $dest -Force
        if ($pin -and $pin -ne $hash) { Write-Warning "MISMATCH for $url : pinned $pin, got $hash (left as it was)"; return $m.Value }
        Write-Host "  $hash"
        return $m.Groups[1].Value + ' = "' + $url + '", ' + $m.Groups[3].Value + ' = "' + $hash + '"'
    })
    [IO.File]::WriteAllText($file, $out, (New-Object Text.UTF8Encoding($false)))
    Write-Host "Done. Engines.cs updated; build and run the tests."
}
finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
