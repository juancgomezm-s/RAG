param([Parameter(Mandatory=$true)][string]$RuntimeDirectory)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$target=[IO.Path]::GetFullPath((Join-Path $repo 'src/Rag.Inference.OmniIk/native'))
$source=[IO.Path]::GetFullPath($RuntimeDirectory).TrimEnd('\','/')
if($source.StartsWith('\\')){throw 'Use an existing local runtime directory'}
$manifest=Get-Content -LiteralPath (Join-Path $target 'omniik-runtime-manifest.json') -Raw|ConvertFrom-Json
foreach($asset in $manifest.bundleFiles){
 if($asset.sha256 -notmatch '^[0-9a-fA-F]{64}$'){throw 'Invalid pinned asset digest'}
 $from=[IO.Path]::GetFullPath((Join-Path $source $asset.relativePath))
 $to=[IO.Path]::GetFullPath((Join-Path $target $asset.relativePath))
 if(-not $from.StartsWith($source+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or -not $to.StartsWith($target+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Asset path escaped its root'}
 if((Get-Item -LiteralPath $from).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked runtime asset is not accepted'}
 if((Get-FileHash -LiteralPath $from -Algorithm SHA256).Hash -ine $asset.sha256){throw 'External runtime does not match the pinned inventory'}
 if(Test-Path -LiteralPath $to){
  if((Get-Item -LiteralPath $to).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked destination asset is not accepted'}
  if((Get-FileHash -LiteralPath $to -Algorithm SHA256).Hash -ine $asset.sha256){throw 'Existing asset differs; it is preserved'}
 }else{
  New-Item -ItemType Directory -Path (Split-Path $to) -Force|Out-Null
  Copy-Item -LiteralPath $from -Destination $to
  if((Get-FileHash -LiteralPath $to -Algorithm SHA256).Hash -ine $asset.sha256){throw 'Copied runtime digest differs'}
 }
}
'Pinned native assets verified for this local build. No download or execution performed.'
