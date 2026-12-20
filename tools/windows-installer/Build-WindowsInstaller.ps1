param([Parameter(Mandatory=$true)][string]$DependencyPayload,
      [Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$deps=[IO.Path]::GetFullPath($DependencyPayload)
$out=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $out){throw 'A new output directory is required; existing delivery preserved'}
$revision=(& git -C $repo rev-parse HEAD).Trim()
if($LASTEXITCODE -ne 0 -or $revision -notmatch '^[a-f0-9]{40}$'){throw 'A committed source revision is required'}
$changes=& git -C $repo status --porcelain --untracked-files=no
if($changes){throw 'Commit tracked changes before creating a release'}
$inventory=Get-Content -LiteralPath (Join-Path $deps 'payload.json') -Raw|ConvertFrom-Json
$payload=Join-Path $out 'payload';$package=Join-Path $out 'package'
New-Item -ItemType Directory -Path $payload,$package|Out-Null
# Reuse only previously inventoried portable runtime dependencies, never an application, state or library.
$count=0
foreach($entry in $inventory.Files){
 if($entry.Path -notmatch '^(python|third-party)/' -or $entry.Path -match '^third-party/(Program.cs|RagSetup.csproj|rag.ico)$'){continue}
 $from=[IO.Path]::GetFullPath((Join-Path $deps $entry.Path));$to=[IO.Path]::GetFullPath((Join-Path $payload $entry.Path))
 if(-not $from.StartsWith($deps+'\',[StringComparison]::OrdinalIgnoreCase) -or -not $to.StartsWith($payload+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Dependency escaped its inventory root'}
 $item=[IO.FileInfo]::new($from)
 $digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([IO.File]::ReadAllBytes($from)))
 if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Length -ne $entry.Bytes -or $digest -ine $entry.Sha256){throw 'Portable dependency differs from its audited inventory'}
 [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to))|Out-Null
 [IO.File]::Copy($from,$to)
 $count++
}
if($count -lt 100){throw 'Incomplete portable Python/Docling dependency payload'}
$env:DOTNET_gcServer='0';$env:DOTNET_GCConserveMemory='9'
$app=Join-Path $payload 'app'
& dotnet publish (Join-Path $repo 'src/Rag.Web/Rag.Web.csproj') -c Release -r win-x64 --self-contained true --nologo -o $app -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:ServerGarbageCollection=false /p:DebugType=none /p:DebugSymbols=false /p:ContinuousIntegrationBuild=true "/p:PathMap=$repo=/_/src" /p:IncludeBundledOmniIkRuntime=false /t:Rebuild *> (Join-Path $out 'app-build.log')
if($LASTEXITCODE -ne 0){throw 'Application publish failed; inspect app-build.log'}
$mcp=Join-Path $payload 'mcp'
& dotnet publish (Join-Path $repo 'src/Rag.Mcp.LocalReadOnly/Rag.Mcp.LocalReadOnly.csproj') -c Release -r win-x64 --self-contained true --nologo -o $mcp -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:DebugType=none /p:DebugSymbols=false /p:ContinuousIntegrationBuild=true "/p:PathMap=$repo=/_/src" /p:IncludeBundledOmniIkRuntime=false /t:Rebuild *> (Join-Path $out 'mcp-build.log')
if($LASTEXITCODE -ne 0){throw 'MCP publish failed; inspect mcp-build.log'}
$setup=Join-Path $out 'setup'
& dotnet publish (Join-Path $PSScriptRoot 'RagSetup.csproj') -c Release --nologo -o $setup -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:DebugSymbols=false /p:ContinuousIntegrationBuild=true "/p:PathMap=$repo=/_/src" /p:RagProductRevision=$revision /t:Rebuild *> (Join-Path $out 'setup-build.log')
if($LASTEXITCODE -ne 0){throw 'Setup publish failed; inspect setup-build.log'}
Copy-Item -LiteralPath (Join-Path $setup 'RagSetup.exe') -Destination (Join-Path $package 'Instalar RAG.exe')
foreach($dll in Get-ChildItem -LiteralPath (Join-Path $payload 'python') -Filter '*.dll'){
 if($dll.Name -match '^(?:msvcp|vcruntime|vccorlib|concrt)'){Copy-Item -LiteralPath $dll.FullName -Destination $app}
}
$worker=Join-Path $payload 'worker';New-Item -ItemType Directory -Path $worker|Out-Null
Copy-Item -LiteralPath (Join-Path $repo 'workers/docling_pdf/extract.py'),(Join-Path $repo 'workers/docling_pdf/figures.py'),(Join-Path $PSScriptRoot 'offline_embeddings.py') -Destination $worker
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination (Join-Path $payload 'RAG-LICENSE.txt')
$source=Join-Path $payload 'source';New-Item -ItemType Directory -Path $source|Out-Null
$sourceArchive=Join-Path $source 'RAG-source.zip'
& git -C $repo archive --format=zip "--output=$sourceArchive" $revision
if($LASTEXITCODE -ne 0){throw 'Corresponding source archive failed'}
$readme=(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'LEEME.txt') -Raw).Replace('REVISION_SELLADA_EN_PAYLOAD_JSON',$revision)
[IO.File]::WriteAllText((Join-Path $payload 'LEEME.txt'),$readme,[Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath (Join-Path $payload 'LEEME.txt') -Destination $package
@{commit=$revision;revision=$revision;package='windows-x64-local-1';openEdgeDefaultEnabled=$false}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $app 'wwwroot/release-info.json') -Encoding utf8NoBOM
$helper=Join-Path $app 'workers/openedge_odbc/read.ps1'
if(-not(Test-Path -LiteralPath $helper) -or (Get-FileHash $helper).Hash -cne (Get-FileHash (Join-Path $repo 'workers/openedge_odbc/read.ps1')).Hash){throw 'Published ODBC helper is absent or changed'}
$files=@(Get-ChildItem -LiteralPath $payload -File -Recurse|ForEach-Object {
 $rel=[IO.Path]::GetRelativePath($payload,$_.FullName).Replace('\','/')
 if(($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -or ($rel -ne 'python/vendor/certifi/cacert.pem' -and $rel -match '\.(pdb|pdf|gguf|safetensors|db|sqlite|pfx|pem|key|log)$|(^|/)(pyvenv.cfg|__pycache__|\.env)(/|$)')){throw "Unexpected data or link in package: $rel"}
 [pscustomobject]@{Path=$rel;Bytes=$_.Length;Sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}
})
@{Revision=$revision;Files=$files}|ConvertTo-Json -Depth 5 -Compress|Set-Content -LiteralPath (Join-Path $payload 'payload.json') -Encoding utf8NoBOM
[IO.Compression.ZipFile]::CreateFromDirectory($payload,(Join-Path $package 'RAG-payload.zip'),[IO.Compression.CompressionLevel]::Optimal,$false)
(Get-FileHash -LiteralPath (Join-Path $package 'RAG-payload.zip')).Hash|Set-Content -LiteralPath (Join-Path $package 'RAG-payload.sha256') -Encoding ascii
$archive=Join-Path $out ('RAG-OpenEdge-'+$revision.Substring(0,7)+'-Windows-x64.zip')
[IO.Compression.ZipFile]::CreateFromDirectory($package,$archive,[IO.Compression.CompressionLevel]::Optimal,$false)
$receipt=@{revision=$revision;archive=$archive;bytes=(Get-Item $archive).Length;sha256=(Get-FileHash $archive).Hash;helperSha256=(Get-FileHash $helper).Hash;portableDependencyFiles=$count;webSha256=(Get-FileHash (Join-Path $app 'Rag.Web.dll')).Hash}
$receipt|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $out 'build-receipt.json') -Encoding utf8NoBOM
$receipt|ConvertTo-Json
