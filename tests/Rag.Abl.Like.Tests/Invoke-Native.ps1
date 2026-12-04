param([Parameter(Mandatory=$true)][string]$InstallationRoot,[Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$output=[IO.Path]::GetFullPath($OutputDirectory)
if(-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $output.StartsWith('\\') -or (Test-Path -LiteralPath $output)){throw 'Fresh absolute local output required'}
New-Item -ItemType Directory -Path $output | Out-Null
# Reuse the reviewed bounded launcher, pinned AVM and isolated -RO -1 copy.
$template=Get-Content (Join-Path $repo 'tests/Rag.Sports2000.ReadOnly.Pilot/Invoke-Lab.ps1') -Raw
$root=Join-Path ([IO.Path]::GetTempPath()) ('rag-sports-examples-'+[guid]::NewGuid().ToString('N'))
$pre=$template.Substring(0,$template.IndexOf("Source 'inc\selection.i'"))
$pre=$pre.Substring($pre.IndexOf('$ErrorActionPreference'))
$pre='$Root='+"'"+$root.Replace("'","''")+"'`n"+'$InstallationRoot='+"'"+$InstallationRoot.Replace("'","''")+"'`n"+$pre
$support=$template.Substring($template.IndexOf('$pf=Join-Path'),[regex]::Match($template,"(?m)^try\{\r?\n    Invoke-Owned 'copy'").Index-$template.IndexOf('$pf=Join-Path'))
$programs=@'
Source 'probe.p' @"
DEFINE TEMP-TABLE ttCatalog NO-UNDO LIKE sports2000.Customer.
"@
Source 'field-like.p' @"
DEFINE TEMP-TABLE ttField NO-UNDO FIELD Number LIKE sports2000.Customer.CustNum.
"@
Source 'except.p' @"
DEFINE TEMP-TABLE ttExcept NO-UNDO LIKE sports2000.Customer EXCEPT Name.
"@
Source 'case-a.p' @"
DEFINE TEMP-TABLE ttCatalog NO-UNDO LIKE sports2000.Customer.
DEFINE BUFFER localRow FOR TEMP-TABLE ttCatalog.
CREATE localRow.
ASSIGN localRow.CustNum = -99.
OUTPUT TO "case-a.txt".
PUT UNFORMATTED "TEMPKEY=" localRow.CustNum SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'case-b.p' @"
DEFINE TEMP-TABLE ttCatalog NO-UNDO LIKE sports2000.Customer.
DEFINE BUFFER localRow FOR TEMP-TABLE ttCatalog.
CREATE localRow.
ASSIGN localRow.CustNum = -99.
DEFINE BUFFER physical FOR sports2000.Customer.
FIND physical WHERE physical.CustNum = 1 NO-LOCK.
BUFFER-COPY physical USING CustNum TO localRow.
OUTPUT TO "case-b.txt".
PUT UNFORMATTED "SOURCEKEY=" physical.CustNum SKIP "TEMPKEY=" localRow.CustNum SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'reference.p' @"
DEFINE BUFFER mf FOR _File.
DEFINE BUFFER ff FOR _Field.
OUTPUT TO "reference.txt".
PUT UNFORMATTED "VERSION=" PROVERSION SKIP "DATABASE=" LDBNAME(1) SKIP.
FOR EACH ff NO-LOCK, FIRST mf NO-LOCK WHERE RECID(mf) = ff._File-recid AND mf._File-name = "Customer":
 PUT UNFORMATTED "FIELD|" ff._Field-name "|" ff._Data-type "|" ff._Extent SKIP.
END.
FIND sports2000.Customer WHERE sports2000.Customer.CustNum = 1 NO-LOCK.
PUT UNFORMATTED "REFERENCEKEY=" sports2000.Customer.CustNum SKIP.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'inspect.p' @"
{probe.p}
DEFINE VARIABLE bh AS HANDLE NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
OUTPUT TO "inspect.txt".
bh = BUFFER ttCatalog:HANDLE.
PUT UNFORMATTED "DATABASE=" bh:DBNAME SKIP.
DO n = 1 TO bh:NUM-FIELDS:
 PUT UNFORMATTED "FIELD|" bh:BUFFER-FIELD(n):NAME "|" LC(bh:BUFFER-FIELD(n):DATA-TYPE) "|" bh:BUFFER-FIELD(n):EXTENT SKIP.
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
DO n = 1 TO 7:
 file = ENTRY(n,"reference.p,probe.p,inspect.p,field-like.p,case-a.p,case-b.p,except.p").
 COMPILE VALUE(file) SAVE INTO "." XREF VALUE(file + ".xref") PREPROCESS VALUE(file + ".pre") DEBUG-LIST VALUE(file + ".debug") NO-ERROR.
 PUT UNFORMATTED file "|ERROR=" COMPILER:ERROR SKIP.
 DO k = 1 TO ERROR-STATUS:NUM-MESSAGES:
  PUT UNFORMATTED ERROR-STATUS:GET-NUMBER(k) "|" ERROR-STATUS:GET-MESSAGE(k) SKIP.
 END.
 IF COMPILER:ERROR AND n < 7 THEN DO: OUTPUT CLOSE. QUIT. END.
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
 $compiled=Get-Content (Join-Path $capture 'compile.txt')
 if($compiled -notcontains 'COMPLETE=YES' -or $compiled -notcontains 'probe.p|ERROR=no' -or $compiled -notcontains 'field-like.p|ERROR=no'){throw 'Compile diagnostic preserved'}
 Invoke-Owned 'reference' $exe ($common+@('-p','reference.r'))
 $receipt.referenceFrozenUtc=[DateTime]::UtcNow.ToString('o')
 $receipt.referenceSha256=(Get-FileHash (Join-Path $capture 'reference.txt')).Hash;Save
 Invoke-Owned 'inspect' $exe ($common+@('-p','inspect.r'))
 $expected=@(Get-Content (Join-Path $capture 'reference.txt') | Where-Object {$_ -like 'FIELD|*'} | Sort-Object)
 $actual=@(Get-Content (Join-Path $capture 'inspect.txt') | Where-Object {$_ -like 'FIELD|*'} | Sort-Object)
 if($expected.Count -eq 0 -or @(Compare-Object $expected $actual).Count -ne 0 -or (Get-Content (Join-Path $capture 'inspect.txt')) -notcontains 'DATABASE=PROGRESST'){throw 'Native schema inheritance contrast failed'}
 Invoke-Owned 'case-a' $exe ($common+@('-p','case-a.r'))
 Invoke-Owned 'case-b' $exe ($common+@('-p','case-b.r'))
 if((Get-Content (Join-Path $capture 'reference.txt')) -notcontains 'REFERENCEKEY=1' -or (Get-Content (Join-Path $capture 'case-a.txt')) -notcontains 'TEMPKEY=-99' -or (Get-Content (Join-Path $capture 'case-b.txt')) -notcontains 'SOURCEKEY=1' -or (Get-Content (Join-Path $capture 'case-b.txt')) -notcontains 'TEMPKEY=1'){throw 'Native A/B contrast failed'}
 $receipt.status='Passed';$receipt.exceptCompiled=($compiled -contains 'except.p|ERROR=no');Save
}catch{$receipt.status='Failed';$receipt.error=$_.Exception.Message;Save;throw}
$hashes=Get-ChildItem $source,$capture -File -Recurse | ForEach-Object {[ordered]@{file=[IO.Path]::GetRelativePath($labRoot,$_.FullName);sha256=(Get-FileHash $_.FullName).Hash.ToLowerInvariant()}}
$hashes | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $labRoot 'hashes.json') -Encoding utf8
Write-Output $labRoot
'@
$generated=Join-Path $output 'native.generated.ps1'
[IO.File]::WriteAllText($generated,$pre+$programs+"`n"+$support+$execute)
$root | Set-Content (Join-Path $output 'native-root.txt') -Encoding utf8
& $generated
