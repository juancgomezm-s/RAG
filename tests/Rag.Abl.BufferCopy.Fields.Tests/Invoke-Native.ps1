param([Parameter(Mandatory=$true)][string]$InstallationRoot,[Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$output=[IO.Path]::GetFullPath($OutputDirectory)
if(-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $output.StartsWith('\\') -or (Test-Path -LiteralPath $output)){throw 'Fresh absolute local output directory required'}
New-Item -ItemType Directory -Path $output|Out-Null
$template=Get-Content (Join-Path $repo 'tests/Rag.Sports2000.ReadOnly.Pilot/Invoke-Lab.ps1') -Raw
# Reuse the reviewed isolated launcher, including the existing binary pin, bounded
# child lifetimes, sanitized Progress environment and non-network -RO database copy.
$root=Join-Path ([IO.Path]::GetTempPath()) ('rag-sports-examples-'+[guid]::NewGuid().ToString('N'))
$pre=$template.Substring(0,$template.IndexOf("Source 'inc\selection.i'"))
$pre=$pre.Substring($pre.IndexOf("$"+'ErrorActionPreference'))
$pre='$Root='+"'"+$root.Replace("'","''")+"'`n"+'$InstallationRoot='+"'"+$InstallationRoot.Replace("'","''")+"'`n"+$pre
$support=$template.Substring($template.IndexOf('$pf=Join-Path'),[regex]::Match($template,"(?m)^try\{\r?\n    Invoke-Owned 'copy'").Index-$template.IndexOf('$pf=Join-Path'))
$programs=@'
Source 'reference.p' @"
DEFINE BUFFER mf FOR _File.
DEFINE BUFFER ff FOR _Field.
OUTPUT TO "reference.txt".
PUT UNFORMATTED "VERSION=" PROVERSION SKIP.
FOR EACH ff NO-LOCK, FIRST mf NO-LOCK WHERE RECID(mf) = ff._File-recid AND mf._File-name = "Customer":
 IF LOOKUP(ff._Field-name,"CustNum,Name,Country") > 0 THEN
  PUT UNFORMATTED "FIELD|" ff._Field-name "|" ff._Data-type "|" ff._Extent SKIP.
END.
FIND Customer WHERE Customer.CustNum = 1 NO-LOCK NO-ERROR.
IF NOT AVAILABLE Customer THEN DO: PUT UNFORMATTED "MISSING" SKIP. OUTPUT CLOSE. QUIT. END.
PUT UNFORMATTED "ROW|" Customer.CustNum "|" Customer.Name "|" Customer.Country SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@
$declaration=@"
/* Own minimal source; dictionary and values independently frozen by reference.p. */
DEFINE TEMP-TABLE ttCard NO-UNDO
 FIELD CustNum AS INTEGER
 FIELD Name AS CHARACTER
 FIELD Country AS CHARACTER.
FIND Customer WHERE Customer.CustNum = 1 NO-LOCK NO-ERROR.
IF NOT AVAILABLE Customer THEN RETURN ERROR "Expected laboratory row missing".
CREATE ttCard.
ASSIGN ttCard.CustNum = -999 ttCard.Name = "UNTOUCHED" ttCard.Country = "UNTOUCHED".
"@
foreach($case in @('plain','except','using')){
 $selection=switch($case){'plain'{''}'except'{' EXCEPT Name'}'using'{' USING CustNum Name'}}
 Source ($case+'.p') ($declaration+"`nBUFFER-COPY Customer"+$selection+" TO ttCard.`n"+@"
OUTPUT TO "$case.txt".
PUT UNFORMATTED "ROW|" ttCard.CustNum "|" ttCard.Name "|" ttCard.Country SKIP
 "TEMPORARY=" TEMP-TABLE ttCard:HANDLE:DBNAME SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
"@)
}
Source 'compile.p' @"
DEFINE VARIABLE file AS CHARACTER NO-UNDO.
DEFINE VARIABLE i AS INTEGER NO-UNDO.
OUTPUT TO "compile.txt".
DO i = 1 TO 4:
 file = ENTRY(i,"reference.p,plain.p,except.p,using.p").
 COMPILE VALUE(file) SAVE INTO "." XREF VALUE(file + ".xref") PREPROCESS VALUE(file + ".pre") DEBUG-LIST VALUE(file + ".debug") NO-ERROR.
 PUT UNFORMATTED file "|ERROR=" COMPILER:ERROR SKIP.
 IF COMPILER:ERROR THEN DO:
  PUT UNFORMATTED ERROR-STATUS:GET-MESSAGE(1) SKIP. OUTPUT CLOSE. QUIT.
 END.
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
 # Freeze independent reference before any product analysis or copy execution.
 Invoke-Owned 'reference' $exe ($common+@('-p','reference.r'))
 $receipt.referenceFrozenUtc=[DateTime]::UtcNow.ToString('o')
 $receipt.referenceSha256=(Get-FileHash (Join-Path $capture 'reference.txt')).Hash
 Save
 foreach($case in @('plain','except','using')){
  Invoke-Owned $case $exe ($common+@('-p',($case+'.r')))
  if((Get-Content (Join-Path $capture ($case+'.txt'))) -notcontains 'COMPLETE=YES'){throw 'Incomplete variant'}
 }
 $receipt.status='Passed';Save
}catch{$receipt.status='Failed';$receipt.error=$_.Exception.Message;Save;throw}
$hashes=Get-ChildItem $source,$capture -File -Recurse|ForEach-Object{@{file=[IO.Path]::GetRelativePath($labRoot,$_.FullName);sha256=(Get-FileHash $_.FullName).Hash}}
$hashes|ConvertTo-Json -Depth 4|Set-Content (Join-Path $labRoot 'hashes.json') -Encoding utf8NoBOM
Write-Output $labRoot
'@
$generated=Join-Path $output 'native.generated.ps1'
[IO.File]::WriteAllText($generated,$pre+$programs+"`n"+$support+$execute)
$root|Set-Content (Join-Path $output 'native-root.txt') -Encoding utf8NoBOM
& $generated
