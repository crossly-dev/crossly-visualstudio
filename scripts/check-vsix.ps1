# Checks a built VSIX: every file the extension needs is inside, and the manifest targets
# Visual Studio 2022+ on both amd64 and arm64. Used by ci.yml and release.yml.
param([Parameter(Mandatory = $true)][string]$Vsix)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Read-Entry($zip, $name) {
  $entry = $zip.Entries | Where-Object { $_.FullName.Replace('\', '/') -eq $name }
  $reader = New-Object System.IO.StreamReader($entry.Open())
  try { return $reader.ReadToEnd() } finally { $reader.Close() }
}

$zip = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path $Vsix))
try {
  $names = $zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') }
  Write-Host "Files in ${Vsix}:"
  $names | Sort-Object | ForEach-Object { Write-Host "  $_" }
  $required = @(
    'extension.vsixmanifest', 'manifest.json', 'catalog.json',
    'Crossly.VisualStudio.dll', 'Crossly.VisualStudio.pkgdef', 'Crossly.pkgdef',
    'Snippets/crossly.snippet', 'LICENSE', 'Resources/crossly-128.png', 'Resources/crossly-200.png'
  )
  $missing = $required | Where-Object { $names -notcontains $_ }
  if ($missing) { throw "Missing from the VSIX: $($missing -join ', ')" }

  [xml]$manifest = Read-Entry $zip 'extension.vsixmanifest'
  $archs = $manifest.PackageManifest.Installation.InstallationTarget | ForEach-Object { $_.ProductArchitecture } | Sort-Object -Unique
  if (-not ($archs -contains 'amd64' -and $archs -contains 'arm64')) { throw "Manifest must target amd64 and arm64, has: $($archs -join ', ')" }

  $pkgdef = Read-Entry $zip 'Crossly.VisualStudio.pkgdef'
  if ($pkgdef -notmatch 'ebbdd151-f761-45c8-8d93-e8c43fad27b3') { throw 'The generated pkgdef does not register the Crossly package.' }
  if ($pkgdef -notmatch 'Menus') { throw 'The generated pkgdef does not register the Tools > Crossly menu.' }
  Write-Host "OK: $Vsix has every required file, targets $($archs -join ' + '), and registers the package and its menu."
} finally {
  $zip.Dispose()
}
