param([Parameter(Mandatory=$true)][string]$InstallationRoot,[Parameter(Mandatory=$true)][string]$OutputDirectory,[switch]$ScalarTypes)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'));$output=[IO.Path]::GetFullPath($OutputDirectory)
if(-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $output.StartsWith('\\') -or (Test-Path -LiteralPath $output)){throw 'Fresh absolute local output required'}
New-Item -ItemType Directory -Path $output | Out-Null
# Existing reviewed launcher: pinned AVM, sanitized environment, bounded children.
$template=Get-Content (Join-Path $repo 'tests/Rag.Sports2000.ReadOnly.Pilot/Invoke-Lab.ps1') -Raw
$root=Join-Path ([IO.Path]::GetTempPath()) ('rag-sports-examples-'+[guid]::NewGuid().ToString('N'))
$pre=$template.Substring(0,$template.IndexOf("Source 'inc\selection.i'"));$pre=$pre.Substring($pre.IndexOf('$ErrorActionPreference'))
$pre='$Root='+"'"+$root.Replace("'","''")+"'`n"+'$InstallationRoot='+"'"+$InstallationRoot.Replace("'","''")+"'`n"+$pre
$support=$template.Substring($template.IndexOf('$pf=Join-Path'),[regex]::Match($template,"(?m)^try\{\r?\n    Invoke-Owned 'copy'").Index-$template.IndexOf('$pf=Join-Path'))
$programs=@'
Source 'probe.p' @"
DEFINE TEMP-TABLE ttField NO-UNDO
 FIELD Number LIKE sports2000.Customer.CustNum
 FIELD Caption LIKE sports2000.Customer.Name.
"@
Source 'short.p' @"
DEFINE TEMP-TABLE ttShort NO-UNDO FIELD Number LIKE Customer.CustNum.
"@
Source 'missing.p' @"
DEFINE TEMP-TABLE ttMissing NO-UNDO FIELD Number LIKE sports2000.Customer.RagMissingField.
"@
Source 'reference.p' @"
DEFINE BUFFER mf FOR _File.
DEFINE BUFFER ff FOR _Field.
OUTPUT TO "reference.txt".
PUT UNFORMATTED "VERSION=" PROVERSION SKIP "DATABASE=" LDBNAME(1) SKIP.
FOR EACH ff NO-LOCK, FIRST mf NO-LOCK WHERE RECID(mf) = ff._File-recid AND mf._File-name = "Customer":
 IF ff._Field-name = "CustNum" OR ff._Field-name = "Name" THEN
  PUT UNFORMATTED "SOURCE|" ff._Field-name "|" LC(ff._Data-type) "|" ff._Extent SKIP.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'inspect.p' @"
{probe.p}
{short.p}
DEFINE VARIABLE bh AS HANDLE NO-UNDO.
DEFINE VARIABLE fh AS HANDLE NO-UNDO.
DEFINE VARIABLE fieldName AS CHARACTER NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
OUTPUT TO "inspect.txt".
bh = BUFFER ttField:HANDLE.
PUT UNFORMATTED "DATABASE=" bh:DBNAME SKIP.
DO n = 1 TO 2:
 fieldName = ENTRY(n,"Number,Caption").
 fh = bh:BUFFER-FIELD(fieldName).
 PUT UNFORMATTED "TARGET|" fieldName "|" LC(fh:DATA-TYPE) "|" fh:EXTENT SKIP.
END.
bh = BUFFER ttShort:HANDLE.
fh = bh:BUFFER-FIELD("Number").
PUT UNFORMATTED "SHORT|Number|" LC(fh:DATA-TYPE) "|" fh:EXTENT SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'compile.p' @"
DEFINE VARIABLE file AS CHARACTER NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
DEFINE VARIABLE k AS INTEGER NO-UNDO.
OUTPUT TO "compile.txt".
DO n = 1 TO 5:
 file = ENTRY(n,"reference.p,probe.p,short.p,inspect.p,missing.p").
 COMPILE VALUE(file) SAVE INTO "." XREF VALUE(file + ".xref") PREPROCESS VALUE(file + ".pre") DEBUG-LIST VALUE(file + ".debug") NO-ERROR.
 PUT UNFORMATTED file "|ERROR=" COMPILER:ERROR SKIP.
 DO k = 1 TO ERROR-STATUS:NUM-MESSAGES:
  PUT UNFORMATTED ERROR-STATUS:GET-NUMBER(k) "|" ERROR-STATUS:GET-MESSAGE(k) SKIP.
 END.
 IF COMPILER:ERROR AND n < 5 THEN DO: OUTPUT CLOSE. QUIT. END.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
'@
# Optional own fixture. Capture dictionary metadata before the product runs;
# inspecting the resulting temporary buffer is an independent AVM comparison.
if($ScalarTypes){$programs+="`n";$programs+=@'
Source 'probe.p' @"
DEFINE TEMP-TABLE ttField NO-UNDO
 FIELD Number LIKE sports2000.Customer.CustNum
 FIELD Caption LIKE sports2000.Customer.Name
 FIELD Net LIKE sports2000.OrderLine.Price
 FIELD OrderedOn LIKE sports2000.Order.OrderDate.
"@
Source 'reference.p' @"
DEFINE BUFFER mf FOR _File.
DEFINE BUFFER ff FOR _Field.
OUTPUT TO "reference.txt".
PUT UNFORMATTED "VERSION=" PROVERSION SKIP "DATABASE=" LDBNAME(1) SKIP.
FOR EACH mf NO-LOCK WHERE mf._File-name = "Customer" OR mf._File-name = "OrderLine" OR mf._File-name = "Order":
 FOR EACH ff NO-LOCK WHERE ff._File-recid = RECID(mf):
  IF mf._File-name = "Customer" AND (ff._Field-name = "CustNum" OR ff._Field-name = "Name") THEN
   PUT UNFORMATTED "SOURCE|" ff._Field-name "|" LC(ff._Data-type) "|" ff._Extent SKIP.
  IF mf._File-name = "OrderLine" AND ff._Field-name = "Price" OR mf._File-name = "Order" AND ff._Field-name = "OrderDate" THEN
   PUT UNFORMATTED "SOURCE|" mf._File-name "." ff._Field-name "|" LC(ff._Data-type) "|" ff._Extent SKIP.
 END.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
OUTPUT TO "catalog.df".
PUT UNFORMATTED 'ADD DATABASE "sports2000"' SKIP.
FOR EACH mf NO-LOCK WHERE mf._File-name = "Customer" OR mf._File-name = "OrderLine" OR mf._File-name = "Order":
 PUT UNFORMATTED 'ADD TABLE "' mf._File-name '"' SKIP.
 FOR EACH ff NO-LOCK WHERE ff._File-recid = RECID(mf):
  PUT UNFORMATTED 'ADD FIELD "' ff._Field-name '" OF "' mf._File-name '" AS ' ff._Data-type SKIP ' EXTENT ' ff._Extent SKIP.
 END.
END.
PUT UNFORMATTED '.' SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'inspect.p' @"
{probe.p}
{short.p}
DEFINE VARIABLE bh AS HANDLE NO-UNDO.
DEFINE VARIABLE fh AS HANDLE NO-UNDO.
DEFINE VARIABLE fieldName AS CHARACTER NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
OUTPUT TO "inspect.txt".
bh = BUFFER ttField:HANDLE.
PUT UNFORMATTED "DATABASE=" bh:DBNAME SKIP.
DO n = 1 TO 4:
 fieldName = ENTRY(n,"Number,Caption,Net,OrderedOn").
 fh = bh:BUFFER-FIELD(fieldName).
 PUT UNFORMATTED "TARGET|" fieldName "|" LC(fh:DATA-TYPE) "|" fh:EXTENT SKIP.
END.
bh = BUFFER ttShort:HANDLE.
fh = bh:BUFFER-FIELD("Number").
PUT UNFORMATTED "SHORT|Number|" LC(fh:DATA-TYPE) "|" fh:EXTENT SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
'@
}
$execute=@'
try{
 Invoke-Owned 'copy' $dbutil @('procopy',"$dlc\sports2000",$db)
 $common=@('-b','-basekey','INI','-ininame',$ini,'-pf',$pf,'-T',(Join-Path $capture 'temp'),'-db',$db,'-ld','sports2000','-RO','-1')
 Invoke-Owned 'compile' $exe ($common+@('-p',(Join-Path $source 'compile.p')))
 $compiled=Get-Content (Join-Path $capture 'compile.txt')
 if($compiled -notcontains 'COMPLETE=YES' -or $compiled -notcontains 'probe.p|ERROR=no' -or $compiled -notcontains 'short.p|ERROR=no' -or $compiled -notcontains 'missing.p|ERROR=yes'){throw 'Compile diagnostic preserved'}
 Invoke-Owned 'reference' $exe ($common+@('-p','reference.r'))
 $receipt.referenceFrozenUtc=[DateTime]::UtcNow.ToString('o');$receipt.referenceSha256=(Get-FileHash (Join-Path $capture 'reference.txt')).Hash;Save
 Invoke-Owned 'inspect' $exe ($common+@('-p','inspect.r'))
 $expected=Get-Content (Join-Path $capture 'reference.txt');$actual=Get-Content (Join-Path $capture 'inspect.txt')
 if($expected -notcontains 'SOURCE|CustNum|integer|0' -or $expected -notcontains 'SOURCE|Name|character|0' -or $actual -notcontains 'TARGET|Number|integer|0' -or $actual -notcontains 'TARGET|Caption|character|0' -or $actual -notcontains 'SHORT|Number|integer|0' -or $actual -notcontains 'DATABASE=PROGRESST'){throw 'Named field metadata contrast failed'}
 if((Get-Content (Join-Path $source 'probe.p') -Raw).Contains('FIELD Net LIKE')){
  if($expected -notcontains 'SOURCE|OrderLine.Price|decimal|0' -or $expected -notcontains 'SOURCE|Order.OrderDate|date|0' -or $actual -notcontains 'TARGET|Net|decimal|0' -or $actual -notcontains 'TARGET|OrderedOn|date|0'){throw 'Extended scalar metadata contrast failed'}
  $receipt['scalarTypesVerified']=$true
 }
 $receipt.status='Passed';Save
}catch{$receipt.status='Failed';$receipt.error=$_.Exception.Message;Save;throw}
$hashes=Get-ChildItem $source,$capture -File -Recurse | ForEach-Object {[ordered]@{file=[IO.Path]::GetRelativePath($labRoot,$_.FullName);sha256=(Get-FileHash $_.FullName).Hash.ToLowerInvariant()}}
$hashes | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $labRoot 'hashes.json') -Encoding utf8
Write-Output $labRoot
'@
$generated=Join-Path $output 'native.generated.ps1';[IO.File]::WriteAllText($generated,$pre+$programs+"`n"+$support+$execute)
$root | Set-Content (Join-Path $output 'native-root.txt') -Encoding utf8
& $generated
