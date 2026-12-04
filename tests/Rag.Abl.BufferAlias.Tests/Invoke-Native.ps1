param([Parameter(Mandatory=$true)][string]$InstallationRoot,[Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$output=[IO.Path]::GetFullPath($OutputDirectory)
if(-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $output.StartsWith('\\') -or (Test-Path -LiteralPath $output)){throw 'Fresh absolute local output required'}
New-Item -ItemType Directory -Path $output | Out-Null
# Same reviewed local launcher, fixed binary hash, owned bounded children and -RO -1 copy.
$template=Get-Content (Join-Path $repo 'tests/Rag.Sports2000.ReadOnly.Pilot/Invoke-Lab.ps1') -Raw
$root=Join-Path ([IO.Path]::GetTempPath()) ('rag-sports-examples-'+[guid]::NewGuid().ToString('N'))
$pre=$template.Substring(0,$template.IndexOf("Source 'inc\selection.i'"))
$pre=$pre.Substring($pre.IndexOf('$ErrorActionPreference'))
$pre='$Root='+"'"+$root.Replace("'","''")+"'`n"+'$InstallationRoot='+"'"+$InstallationRoot.Replace("'","''")+"'`n"+$pre
$support=$template.Substring($template.IndexOf('$pf=Join-Path'),[regex]::Match($template,"(?m)^try\{\r?\n    Invoke-Owned 'copy'").Index-$template.IndexOf('$pf=Join-Path'))
$programs=@'
Source 'reference.p' @"
DEFINE BUFFER mf FOR _File.
DEFINE BUFFER ff FOR _Field.
OUTPUT TO "reference.txt".
PUT UNFORMATTED "VERSION=" PROVERSION SKIP "DATABASE=" LDBNAME(1) SKIP.
FOR EACH ff NO-LOCK, FIRST mf NO-LOCK WHERE RECID(mf) = ff._File-recid AND mf._File-name = "Customer":
 IF ff._Field-name = "CustNum" THEN PUT UNFORMATTED "FIELD|" ff._Field-name "|" ff._Data-type "|" ff._Extent SKIP.
END.
FIND sports2000.Customer WHERE sports2000.Customer.CustNum = 1 NO-LOCK NO-ERROR.
PUT UNFORMATTED "FOUND=" AVAILABLE sports2000.Customer SKIP.
IF AVAILABLE sports2000.Customer THEN PUT UNFORMATTED "KEY=" sports2000.Customer.CustNum SKIP.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'probe.p' @"
/* Own laboratory source; physical alias and explicit temp alias share a table name. */
DEFINE TEMP-TABLE Customer NO-UNDO FIELD CustNum AS INTEGER.
DEFINE BUFFER physical FOR Customer.
DEFINE BUFFER localRow FOR TEMP-TABLE Customer.
DEFINE VARIABLE counted AS INTEGER NO-UNDO.
FIND physical WHERE physical.CustNum = 1 NO-LOCK NO-ERROR.
OUTPUT TO "probe.txt".
PUT UNFORMATTED "FOUND=" AVAILABLE physical SKIP.
FOR EACH physical NO-LOCK WHERE physical.CustNum = 1:
 counted = counted + 1.
END.
CREATE localRow.
ASSIGN localRow.CustNum = -99.
FIND localRow WHERE localRow.CustNum = -99 NO-LOCK NO-ERROR.
PUT UNFORMATTED "COUNT=" counted SKIP "TEMPKEY=" localRow.CustNum SKIP
 "PHYSICAL-DB=" BUFFER physical:HANDLE:DBNAME SKIP
 "TEMP-DB=" BUFFER localRow:HANDLE:DBNAME SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'compile.p' @"
DEFINE VARIABLE file AS CHARACTER NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
OUTPUT TO "compile.txt".
DO n = 1 TO 2:
 file = ENTRY(n,"reference.p,probe.p").
 COMPILE VALUE(file) SAVE INTO "." XREF VALUE(file + ".xref") PREPROCESS VALUE(file + ".pre") DEBUG-LIST VALUE(file + ".debug") NO-ERROR.
 PUT UNFORMATTED file "|ERROR=" COMPILER:ERROR SKIP.
 IF COMPILER:ERROR THEN DO: PUT UNFORMATTED ERROR-STATUS:GET-MESSAGE(1) SKIP. OUTPUT CLOSE. QUIT. END.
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
 $receipt.referenceFrozenUtc=[DateTime]::UtcNow.ToString('o')
 $receipt.referenceSha256=(Get-FileHash (Join-Path $capture 'reference.txt')).Hash
 Save
 Invoke-Owned 'probe' $exe ($common+@('-p','probe.r'))
 $actual=Get-Content (Join-Path $capture 'probe.txt')
 if($actual -notcontains 'FOUND=yes' -or $actual -notcontains 'COUNT=1' -or $actual -notcontains 'TEMPKEY=-99' -or $actual -notcontains 'PHYSICAL-DB=sports2000' -or $actual -notcontains 'COMPLETE=YES'){throw 'Native contrast failed; inspect captured values'}
 $receipt.status='Passed';Save
}catch{$receipt.status='Failed';$receipt.error=$_.Exception.Message;Save;throw}
$hashes=Get-ChildItem $source,$capture -File -Recurse | ForEach-Object {[ordered]@{file=[IO.Path]::GetRelativePath($labRoot,$_.FullName);sha256=(Get-FileHash $_.FullName).Hash.ToLowerInvariant()}}
$hashes | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $labRoot 'hashes.json') -Encoding utf8
Write-Output $labRoot
'@
$generated=Join-Path $output 'native.generated.ps1'
[IO.File]::WriteAllText($generated,$pre+$programs+"`n"+$support+$execute)
$root | Set-Content (Join-Path $output 'native-root.txt') -Encoding utf8
& $generated
