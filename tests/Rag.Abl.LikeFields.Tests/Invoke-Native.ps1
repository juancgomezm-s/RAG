param([Parameter(Mandatory=$true)][string]$InstallationRoot,[Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'));$output=[IO.Path]::GetFullPath($OutputDirectory)
if(-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $output.StartsWith('\\') -or (Test-Path -LiteralPath $output)){throw 'Fresh absolute local output required'}
New-Item -ItemType Directory -Path $output | Out-Null
$template=Get-Content (Join-Path $repo 'tests/Rag.Sports2000.ReadOnly.Pilot/Invoke-Lab.ps1') -Raw
$root=Join-Path ([IO.Path]::GetTempPath()) ('rag-sports-examples-'+[guid]::NewGuid().ToString('N'))
$pre=$template.Substring(0,$template.IndexOf("Source 'inc\selection.i'"));$pre=$pre.Substring($pre.IndexOf('$ErrorActionPreference'))
$pre='$Root='+"'"+$root.Replace("'","''")+"'`n"+'$InstallationRoot='+"'"+$InstallationRoot.Replace("'","''")+"'`n"+$pre
$support=$template.Substring($template.IndexOf('$pf=Join-Path'),[regex]::Match($template,"(?m)^try\{\r?\n    Invoke-Owned 'copy'").Index-$template.IndexOf('$pf=Join-Path'))
$programs=@'
Source 'probe.p' @"
DEFINE TEMP-TABLE ttCatalog NO-UNDO LIKE sports2000.Customer
 FIELD LocalMarker AS CHARACTER.
"@
Source 'reference.p' @"
DEFINE BUFFER mf FOR _File.
DEFINE BUFFER ff FOR _Field.
OUTPUT TO "reference.txt".
PUT UNFORMATTED "VERSION=" PROVERSION SKIP "DATABASE=" LDBNAME(1) SKIP.
FOR EACH ff NO-LOCK, FIRST mf NO-LOCK WHERE RECID(mf) = ff._File-recid AND mf._File-name = "Customer":
 PUT UNFORMATTED "FIELD|" ff._Field-name "|" LC(ff._Data-type) "|" ff._Extent SKIP.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
OUTPUT TO "catalog.df".
PUT UNFORMATTED 'ADD DATABASE "sports2000"' SKIP 'ADD TABLE "Customer"' SKIP.
FOR EACH ff NO-LOCK, FIRST mf NO-LOCK WHERE RECID(mf) = ff._File-recid AND mf._File-name = "Customer":
 PUT UNFORMATTED 'ADD FIELD "' ff._Field-name '" OF "Customer" AS ' ff._Data-type SKIP ' EXTENT ' ff._Extent SKIP.
END.
PUT UNFORMATTED '.' SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'inspect.p' @"
{probe.p}
DEFINE VARIABLE bh AS HANDLE NO-UNDO.
DEFINE VARIABLE fh AS HANDLE NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
OUTPUT TO "inspect.txt".
bh = BUFFER ttCatalog:HANDLE.
PUT UNFORMATTED "DATABASE=" bh:DBNAME SKIP.
DO n = 1 TO bh:NUM-FIELDS:
 fh = bh:BUFFER-FIELD(n).
 PUT UNFORMATTED "FIELD|" fh:NAME "|" LC(fh:DATA-TYPE) "|" fh:EXTENT SKIP.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'compile.p' @"
DEFINE VARIABLE file AS CHARACTER NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
DEFINE VARIABLE k AS INTEGER NO-UNDO.
OUTPUT TO "compile.txt".
DO n = 1 TO 3:
 file = ENTRY(n,"reference.p,probe.p,inspect.p").
 COMPILE VALUE(file) SAVE INTO "." XREF VALUE(file + ".xref") PREPROCESS VALUE(file + ".pre") DEBUG-LIST VALUE(file + ".debug") NO-ERROR.
 PUT UNFORMATTED file "|ERROR=" COMPILER:ERROR SKIP.
 DO k = 1 TO ERROR-STATUS:NUM-MESSAGES:
  PUT UNFORMATTED ERROR-STATUS:GET-NUMBER(k) "|" ERROR-STATUS:GET-MESSAGE(k) SKIP.
 END.
 IF COMPILER:ERROR THEN DO: OUTPUT CLOSE. QUIT. END.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
'@
$execute=@'
try{
 Invoke-Owned 'copy' $dbutil @('procopy',"$dlc\sports2000",$db)
 $common=@('-b','-basekey','INI','-ininame',$ini,'-pf',$pf,'-T',(Join-Path $capture 'temp'),'-db',$db,'-ld','sports2000','-RO','-1')
 Invoke-Owned 'compile' $exe ($common+@('-p',(Join-Path $source 'compile.p')))
 if((Get-Content (Join-Path $capture 'compile.txt')) -notcontains 'COMPLETE=YES'){throw 'Compile diagnostic preserved'}
 Invoke-Owned 'reference' $exe ($common+@('-p','reference.r'))
 $receipt.referenceFrozenUtc=[DateTime]::UtcNow.ToString('o');$receipt.referenceSha256=(Get-FileHash (Join-Path $capture 'reference.txt')).Hash;Save
 Invoke-Owned 'inspect' $exe ($common+@('-p','inspect.r'))
 $expected=@(Get-Content (Join-Path $capture 'reference.txt') | Where-Object {$_ -like 'FIELD|*'} | Sort-Object)
 $actual=@(Get-Content (Join-Path $capture 'inspect.txt') | Where-Object {$_ -like 'FIELD|*' -and $_ -notlike 'FIELD|LocalMarker|*'} | Sort-Object)
 if($expected.Count -eq 0 -or @(Compare-Object $expected $actual).Count -ne 0 -or (Get-Content (Join-Path $capture 'inspect.txt')) -notcontains 'FIELD|LocalMarker|character|0'){throw 'Native field metadata contrast failed'}
 $receipt.status='Passed';$receipt.inheritedFieldCount=$expected.Count;Save
}catch{$receipt.status='Failed';$receipt.error=$_.Exception.Message;Save;throw}
$hashes=Get-ChildItem $source,$capture -File -Recurse | ForEach-Object {[ordered]@{file=[IO.Path]::GetRelativePath($labRoot,$_.FullName);sha256=(Get-FileHash $_.FullName).Hash.ToLowerInvariant()}}
$hashes | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $labRoot 'hashes.json') -Encoding utf8
Write-Output $labRoot
'@
$generated=Join-Path $output 'native.generated.ps1';[IO.File]::WriteAllText($generated,$pre+$programs+"`n"+$support+$execute)
$root | Set-Content (Join-Path $output 'native-root.txt') -Encoding utf8
& $generated
