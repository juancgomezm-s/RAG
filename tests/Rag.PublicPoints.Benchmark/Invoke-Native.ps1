param([Parameter(Mandatory=$true)][string]$InstallationRoot,[Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'));$output=[IO.Path]::GetFullPath($OutputDirectory)
if(-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $output.StartsWith('\\') -or (Test-Path -LiteralPath $output)){throw 'Fresh absolute local output required'}
New-Item -ItemType Directory -Path $output|Out-Null
$template=Get-Content -Encoding utf8 (Join-Path $repo 'tests/Rag.Sports2000.ReadOnly.Pilot/Invoke-Lab.ps1') -Raw
$root=Join-Path ([IO.Path]::GetTempPath()) ('rag-sports-examples-'+[guid]::NewGuid().ToString('N'))
$pre=$template.Substring(0,$template.IndexOf("Source 'inc\selection.i'"));$pre=$pre.Substring($pre.IndexOf('$ErrorActionPreference'))
$pre='$Root='+"'"+$root.Replace("'","''")+"'`n"+'$InstallationRoot='+"'"+$InstallationRoot.Replace("'","''")+"'`n"+$pre
$support=$template.Substring($template.IndexOf('$pf=Join-Path'),[regex]::Match($template,"(?m)^try\{\r?\n    Invoke-Owned 'copy'").Index-$template.IndexOf('$pf=Join-Path'))
$programs=@'
Source 'last-order.p' @"
/* Own benchmark policy, not an Odoo last-order rule. */
DEFINE BUFFER selected FOR sports2000.Order.
OUTPUT TO "selected.txt".
FOR EACH selected NO-LOCK WHERE selected.CustNum = 1 AND selected.OrderDate <> ?
 BY selected.OrderDate DESCENDING BY selected.OrderNum DESCENDING:
 PUT UNFORMATTED "LAST|" selected.OrderNum "|" YEAR(selected.OrderDate) "|" MONTH(selected.OrderDate) "|" DAY(selected.OrderDate) SKIP.
 LEAVE.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'empty.p' @"
OUTPUT TO "empty.txt".
FOR EACH sports2000.Order NO-LOCK WHERE sports2000.Order.CustNum = 99999999:
 PUT UNFORMATTED "UNEXPECTED" SKIP.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'reference.p' @"
/* Independent accumulator; never calls the sorted selector. */
DEFINE VARIABLE lastDate AS DATE NO-UNDO.
DEFINE VARIABLE lastNum AS INTEGER NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
DEFINE BUFFER mf FOR _File.
DEFINE BUFFER ff FOR _Field.
OUTPUT TO "orders.txt".
FOR EACH sports2000.Order NO-LOCK WHERE sports2000.Order.CustNum = 1 AND sports2000.Order.OrderDate <> ?:
 n = n + 1.
 PUT UNFORMATTED "ORDER|" sports2000.Order.OrderNum "|" YEAR(sports2000.Order.OrderDate) "|" MONTH(sports2000.Order.OrderDate) "|" DAY(sports2000.Order.OrderDate) SKIP.
 FOR EACH sports2000.OrderLine NO-LOCK WHERE sports2000.OrderLine.OrderNum = sports2000.Order.OrderNum:
  PUT UNFORMATTED "LINE|" sports2000.OrderLine.OrderNum "|" sports2000.OrderLine.LineNum "|" sports2000.OrderLine.Qty "|" sports2000.OrderLine.Price SKIP.
 END.
 IF lastDate = ? OR sports2000.Order.OrderDate > lastDate OR (sports2000.Order.OrderDate = lastDate AND sports2000.Order.OrderNum > lastNum) THEN DO:
  lastDate = sports2000.Order.OrderDate.
  lastNum = sports2000.Order.OrderNum.
 END.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
OUTPUT TO "reference.txt".
IF n > 0 THEN PUT UNFORMATTED "LAST|" lastNum "|" YEAR(lastDate) "|" MONTH(lastDate) "|" DAY(lastDate) SKIP.
PUT UNFORMATTED "COUNT|" n SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
OUTPUT TO "catalog.df".
PUT UNFORMATTED 'ADD DATABASE "sports2000"' SKIP 'ADD TABLE "Order"' SKIP.
FOR EACH ff NO-LOCK, FIRST mf NO-LOCK WHERE RECID(mf) = ff._File-recid AND mf._File-name = "Order":
 PUT UNFORMATTED 'ADD FIELD "' ff._Field-name '" OF "Order" AS ' ff._Data-type SKIP ' EXTENT ' ff._Extent SKIP.
END.
PUT UNFORMATTED '.' SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'tie.p' @"
DEFINE TEMP-TABLE ttTie NO-UNDO FIELD Num AS INTEGER FIELD AtDate AS DATE.
CREATE ttTie. ASSIGN ttTie.Num = 100 ttTie.AtDate = DATE(1,2,2020).
CREATE ttTie. ASSIGN ttTie.Num = 200 ttTie.AtDate = DATE(1,2,2020).
OUTPUT TO "tie.txt".
FOR EACH ttTie BY ttTie.AtDate DESCENDING BY ttTie.Num DESCENDING:
 PUT UNFORMATTED "TIE|" ttTie.Num SKIP.
 LEAVE.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
Source 'compile.p' @"
DEFINE VARIABLE file AS CHARACTER NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
OUTPUT TO "compile.txt".
DO n = 1 TO 4:
 file = ENTRY(n,"reference.p,last-order.p,empty.p,tie.p").
 COMPILE VALUE(file) SAVE INTO "." XREF VALUE(file + ".xref") PREPROCESS VALUE(file + ".pre") DEBUG-LIST VALUE(file + ".debug") NO-ERROR.
 PUT UNFORMATTED file "|ERROR=" COMPILER:ERROR SKIP.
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
 if((Get-Content (Join-Path $capture 'compile.txt')) -notcontains 'COMPLETE=YES'){throw 'Compile diagnostics preserved'}
 Invoke-Owned 'reference' $exe ($common+@('-p','reference.r'))
 $receipt['referenceFrozenUtc']=[DateTime]::UtcNow.ToString('o');$receipt['referenceSha256']=(Get-FileHash (Join-Path $capture 'reference.txt')).Hash.ToLowerInvariant();Save
 foreach($name in @('last-order','empty','tie')){Invoke-Owned $name $exe ($common+@('-p',"$name.r"))}
 $expected=@(Get-Content (Join-Path $capture 'reference.txt')|Where-Object {$_ -like 'LAST|*'})
 $actual=@(Get-Content (Join-Path $capture 'selected.txt')|Where-Object {$_ -like 'LAST|*'})
 if($expected.Count -ne 1 -or $actual.Count -ne 1 -or $expected[0] -cne $actual[0]){throw 'Independent native last-order mismatch'}
 if((Get-Content (Join-Path $capture 'empty.txt')) -contains 'UNEXPECTED' -or (Get-Content (Join-Path $capture 'tie.txt')) -notcontains 'TIE|200'){throw 'Empty/tie control failed'}
 $receipt['status']='Passed';Save
}catch{$receipt['status']='Failed';$receipt['error']=$_.Exception.Message;Save;throw}
$hashes=Get-ChildItem $source,$capture -File -Recurse|ForEach-Object {[ordered]@{file=[IO.Path]::GetRelativePath($labRoot,$_.FullName);sha256=(Get-FileHash $_.FullName).Hash.ToLowerInvariant()}}
$hashes|ConvertTo-Json -Depth 4|Set-Content (Join-Path $labRoot 'hashes.json') -Encoding utf8
Write-Output $labRoot
'@
[IO.File]::WriteAllText((Join-Path $output 'native.generated.ps1'),$pre+$programs+"`n"+$support+$execute)
$root|Set-Content (Join-Path $output 'native-root.txt') -Encoding utf8
& (Join-Path $output 'native.generated.ps1')
