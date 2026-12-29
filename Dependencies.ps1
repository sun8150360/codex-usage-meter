# Run from the build directory. Only missing, pinned NuGet packages require internet.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$deps = Join-Path (Get-Location) 'deps'
New-Item -ItemType Directory -Force -Path $deps | Out-Null
$license = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'THIRD-PARTY.txt'))
$packages = @(
    'zstdsharp.port|0.8.7|net462|ZstdSharp|5ACB834D93AFDD382213C355FD35DB29130706C64A81607C88374A2ABF4EBC0A',
    'system.memory|4.5.5|net461|System.Memory|10F43DA352A29FB2B3188E4EDD4DCF5100194C8B526E4F61FE2E2B5623775A22',
    'system.runtime.compilerservices.unsafe|6.0.0|net461|System.Runtime.CompilerServices.Unsafe|6C41B53E70E9EEE298CFF3A02CE5ACDD15B04125589BE0273F0566026720A762',
    'system.threading.tasks.extensions|4.5.4|net461|System.Threading.Tasks.Extensions|A304A963CC0796C5179F9C6B7D8022BBCE3B2FA7C029EB6196F631F7B462D678',
    'system.buffers|4.5.1|net461|System.Buffers|C30B3DD2C7E2F4CEE4B823D692FD42118309B42AB1F5007F923D329A5B0D6B12',
    'system.numerics.vectors|4.5.0|net46|System.Numerics.Vectors|A9D49320581FDA1B4F4BE6212C68C01A22CDF228026099C20A8EABEFCF90F9CF'
)
foreach ($line in $packages) {
    $name,$version,$target,$dll,$hash = $line.Split('|')
    $file = "$name.$version.nupkg"
    $archive = Join-Path $deps $file
    if (!(Test-Path -LiteralPath $archive)) {
        Invoke-WebRequest -UseBasicParsing -Uri "https://api.nuget.org/v3-flatcontainer/$name/$version/$file" -OutFile $archive
    }
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash -ne $hash) {
        throw "Package checksum mismatch: $file"
    }
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $entry = $zip.GetEntry("lib/$target/$dll.dll")
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $deps "$dll.dll"), $true)
        foreach ($item in $zip.Entries | Where-Object FullName -Match '^(LICENSE|THIRD-PARTY-NOTICES).TXT$') {
            $reader = New-Object IO.StreamReader($item.Open())
            try { $license += "`n`n$file - $($item.Name)`n"+$reader.ReadToEnd() } finally { $reader.Dispose() }
        }
    } finally { $zip.Dispose() }
    "/resource:deps\$dll.dll,$dll.dll"
}
[IO.File]::WriteAllText((Join-Path $deps 'notices.txt'), $license)
'/resource:deps\notices.txt,notices.txt'
