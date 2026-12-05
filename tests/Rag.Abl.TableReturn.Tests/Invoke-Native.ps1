param([Parameter(Mandatory=$true)][string]$InstallationRoot,[Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'));$output=[IO.Path]::GetFullPath($OutputDirectory)
if(-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $output.StartsWith('\\') -or (Test-Path -LiteralPath $output)){throw 'Fresh absolute local output required'}
New-Item -ItemType Directory -Path $output | Out-Null
# Reuse the pinned 11.7 launcher and its bounded owned children, isolated INI/PF,
# PROPATH and physical Sports2000 copy. Never run the documentation's GUI.
$template=Get-Content -Encoding utf8 (Join-Path $repo 'tests/Rag.Sports2000.ReadOnly.Pilot/Invoke-Lab.ps1') -Raw
$root=Join-Path ([IO.Path]::GetTempPath()) ('rag-sports-examples-'+[guid]::NewGuid().ToString('N'))
$pre=$template.Substring(0,$template.IndexOf("Source 'inc\selection.i'"));$pre=$pre.Substring($pre.IndexOf('$ErrorActionPreference'))
$pre='$Root='+"'"+$root.Replace("'","''")+"'`n"+'$InstallationRoot='+"'"+$InstallationRoot.Replace("'","''")+"'`n"+$pre
$support=$template.Substring($template.IndexOf('$pf=Join-Path'),[regex]::Match($template,"(?m)^try\{\r?\n    Invoke-Owned 'copy'").Index-$template.IndexOf('$pf=Join-Path'))
$programs=@'
Source 'line-shape.i' @"
/* Own laboratory adaptation: schema shape, not a physical read. */
DEFINE TEMP-TABLE ttLines NO-UNDO LIKE sports2000.OrderLine
 FIELD ItemLabel LIKE sports2000.Item.ItemName
 FIELD ShippingWeight AS DECIMAL.
"@
Source 'fetch-lines.p' @"
{line-shape.i}
DEFINE INPUT PARAMETER requestedOrder AS INTEGER NO-UNDO.
DEFINE OUTPUT PARAMETER TABLE FOR ttLines.
FOR EACH sports2000.OrderLine NO-LOCK WHERE sports2000.OrderLine.OrderNum = requestedOrder:
 FIND sports2000.Item WHERE sports2000.Item.ItemNum = sports2000.OrderLine.ItemNum NO-LOCK NO-ERROR.
 IF AVAILABLE sports2000.Item THEN DO:
  CREATE ttLines.
  BUFFER-COPY sports2000.OrderLine TO ttLines
   ASSIGN ttLines.ItemLabel = sports2000.Item.ItemName
          ttLines.ShippingWeight = sports2000.OrderLine.Qty * sports2000.Item.Weight.
 END.
END.
"@
Source 'caller.p' @"
{line-shape.i}
DEFINE VARIABLE requestedOrder AS INTEGER NO-UNDO.
DEFINE VARIABLE h AS HANDLE NO-UNDO.
DEFINE VARIABLE f AS HANDLE NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
requestedOrder = INTEGER(SESSION:PARAMETER).
RUN fetch-lines.p (INPUT requestedOrder, OUTPUT TABLE ttLines).
OUTPUT TO VALUE("returned-" + SESSION:PARAMETER + ".txt").
FOR EACH ttLines BY ttLines.OrderNum BY ttLines.LineNum:
 h = BUFFER ttLines:HANDLE.
 DO n = 1 TO h:NUM-FIELDS:
  f = h:BUFFER-FIELD(n).
  PUT UNFORMATTED "R|" ttLines.OrderNum "|" ttLines.LineNum "|" f:NAME "|" f:BUFFER-VALUE SKIP.
 END.
END.
PUT UNFORMATTED "TEMPORARY=" BUFFER ttLines:DBNAME SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
"@
Source 'reference.p' @"
/* Independent direct query. Does not call fetch-lines or use its include/temp-table. */
DEFINE VARIABLE presentOrder AS INTEGER NO-UNDO.
DEFINE VARIABLE missingOrder AS INTEGER NO-UNDO.
DEFINE VARIABLE h AS HANDLE NO-UNDO.
DEFINE VARIABLE f AS HANDLE NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
DEFINE BUFFER mf FOR _File.
DEFINE BUFFER ff FOR _Field.
FIND FIRST sports2000.OrderLine NO-LOCK NO-ERROR.
IF NOT AVAILABLE sports2000.OrderLine THEN RETURN ERROR "Laboratory requires an order line".
presentOrder = sports2000.OrderLine.OrderNum.
FIND LAST sports2000.Order NO-LOCK NO-ERROR.
missingOrder = sports2000.Order.OrderNum + 1.
FIND sports2000.Order WHERE sports2000.Order.OrderNum = missingOrder NO-LOCK NO-ERROR.
IF AVAILABLE sports2000.Order THEN RETURN ERROR "Negative order exists".
IF CAN-FIND(FIRST sports2000.OrderLine WHERE sports2000.OrderLine.OrderNum = missingOrder) THEN RETURN ERROR "Negative selector is not absent".
OUTPUT TO "selectors.txt".
PUT UNFORMATTED "present=" presentOrder SKIP "missing=" missingOrder SKIP "VERSION=" PROVERSION SKIP.
OUTPUT CLOSE.
OUTPUT TO VALUE("reference-" + STRING(presentOrder) + ".txt").
FOR EACH sports2000.OrderLine NO-LOCK WHERE sports2000.OrderLine.OrderNum = presentOrder BY sports2000.OrderLine.LineNum:
 FIND sports2000.Item WHERE sports2000.Item.ItemNum = sports2000.OrderLine.ItemNum NO-LOCK NO-ERROR.
 IF AVAILABLE sports2000.Item THEN DO:
  h = BUFFER sports2000.OrderLine:HANDLE.
  DO n = 1 TO h:NUM-FIELDS:
   f = h:BUFFER-FIELD(n).
   PUT UNFORMATTED "R|" sports2000.OrderLine.OrderNum "|" sports2000.OrderLine.LineNum "|" f:NAME "|" f:BUFFER-VALUE SKIP.
  END.
  PUT UNFORMATTED "R|" sports2000.OrderLine.OrderNum "|" sports2000.OrderLine.LineNum "|ItemLabel|" sports2000.Item.ItemName SKIP
   "R|" sports2000.OrderLine.OrderNum "|" sports2000.OrderLine.LineNum "|ShippingWeight|" sports2000.OrderLine.Qty * sports2000.Item.Weight SKIP.
 END.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
OUTPUT TO VALUE("reference-" + STRING(missingOrder) + ".txt").
FOR EACH sports2000.OrderLine NO-LOCK WHERE sports2000.OrderLine.OrderNum = missingOrder:
 PUT UNFORMATTED "UNEXPECTED-ROW" SKIP.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
OUTPUT TO "catalog.df".
PUT UNFORMATTED 'ADD DATABASE "sports2000"' SKIP.
FOR EACH mf NO-LOCK WHERE mf._File-name = "OrderLine" OR mf._File-name = "Item":
 PUT UNFORMATTED 'ADD TABLE "' mf._File-name '"' SKIP.
 FOR EACH ff NO-LOCK WHERE ff._File-recid = RECID(mf):
  PUT UNFORMATTED 'ADD FIELD "' ff._Field-name '" OF "' mf._File-name '" AS ' ff._Data-type SKIP ' EXTENT ' ff._Extent SKIP.
 END.
END.
PUT UNFORMATTED '.' SKIP.
OUTPUT CLOSE.
"@
Source 'compile.p' @"
DEFINE VARIABLE file AS CHARACTER NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
DEFINE VARIABLE k AS INTEGER NO-UNDO.
OUTPUT TO "compile.txt".
DO n = 1 TO 3:
 file = ENTRY(n,"reference.p,fetch-lines.p,caller.p").
 COMPILE VALUE(file) SAVE INTO "." XREF VALUE(file + ".xref") PREPROCESS VALUE(file + ".pre") DEBUG-LIST VALUE(file + ".debug") NO-ERROR.
 PUT UNFORMATTED file "|ERROR=" COMPILER:ERROR SKIP.
 DO k = 1 TO ERROR-STATUS:NUM-MESSAGES:
  PUT UNFORMATTED ERROR-STATUS:GET-NUMBER(k) "|" ERROR-STATUS:GET-MESSAGE(k) SKIP.
 END.
 IF COMPILER:ERROR THEN DO: OUTPUT CLOSE. QUIT. END.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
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
 $receipt.referenceHashes=@(Get-ChildItem $capture -File | Where-Object {$_.Name -like 'reference-*.txt' -or $_.Name -in @('catalog.df','selectors.txt')} | ForEach-Object {@{file=$_.Name;sha256=(Get-FileHash $_.FullName).Hash}})
 Save
 $selectors=@{};Get-Content (Join-Path $capture 'selectors.txt') | ForEach-Object { $pair=$_ -split '=',2;$selectors[$pair[0]]=$pair[1] }
 foreach($case in @('present','missing')){
  $number=$selectors[$case];if($number -notmatch '^\d+$'){throw 'Missing numeric selector'}
  Invoke-Owned $case $exe ($common+@('-p','caller.r','-param',$number,'-clientlog',(Join-Path $capture ($case+'.trace.log')),'-logginglevel','3','-logentrytypes','4GLTrace:3,4GLMessages'))
  $expected=@(Get-Content (Join-Path $capture ('reference-'+$number+'.txt')) | Where-Object {$_ -like 'R|*'} | Sort-Object)
  $actual=@(Get-Content (Join-Path $capture ('returned-'+$number+'.txt')) | Where-Object {$_ -like 'R|*'} | Sort-Object)
  if(($expected -join "`n") -cne ($actual -join "`n")){throw 'Independent field-by-name comparison failed'}
  if($case -eq 'present' -and ($actual.Count -eq 0 -or -not @($actual|Where-Object {$_ -like '*|ShippingWeight|*'}).Count)){throw 'No positive rows/weight'}
  if($case -eq 'missing' -and $actual.Count -ne 0){throw 'Negative returned rows'}
  if((Get-Content (Join-Path $capture ('returned-'+$number+'.txt'))) -notcontains 'COMPLETE=YES'){throw 'Incomplete returned table'}
  $receipt[$case]=@{order=[int]$number;fieldValues=$actual.Count;lines=@($actual|ForEach-Object {($_ -split '\|')[1..2] -join '|'}|Select-Object -Unique).Count;comparison='Passed'}
 }
 $receipt.status='Passed';Save
}catch{$receipt.status='Failed';$receipt.error=$_.Exception.Message;Save;throw}
$hashes=Get-ChildItem $source,$capture -File -Recurse | ForEach-Object {@{file=[IO.Path]::GetRelativePath($labRoot,$_.FullName);sha256=(Get-FileHash $_.FullName).Hash}}
$hashes | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $labRoot 'hashes.json') -Encoding utf8NoBOM
Write-Output $labRoot
'@
$generated=Join-Path $output 'native.generated.ps1';[IO.File]::WriteAllText($generated,$pre+$programs+"`n"+$support+$execute)
$root | Set-Content (Join-Path $output 'native-root.txt') -Encoding utf8NoBOM
& $generated
