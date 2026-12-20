param([Parameter(Mandatory=$true)][string]$InstallationRoot,[Parameter(Mandatory=$true)][string]$RecordRoot,[Parameter(Mandatory=$true)][string]$OutputDirectory,[switch]$SchemaMap,[switch]$Callbacks)
$ErrorActionPreference='Stop'
if($Callbacks -and -not $SchemaMap){throw 'Callbacks require explicit schema/map capture'}
$root=[IO.Path]::GetFullPath($OutputDirectory);$record=[IO.Path]::GetFullPath($RecordRoot);$dlc=[IO.Path]::GetFullPath($InstallationRoot)
if(-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $root.StartsWith('\\') -or (Test-Path -LiteralPath $root)){throw 'Fresh absolute local QA output required'}
$exe=Join-Path $dlc 'bin\_progres.exe';$dbutil=Join-Path $dlc 'bin\_dbutil.exe'
if((Get-FileHash -LiteralPath $exe).Hash -ine '42220641518B1EF139A2A9B47231AA1DA3AF197197305D23199AFDD5FCFF8A96'){throw 'Unexpected AVM'}
$reference=Join-Path $record 'reference-before-rag.json'
if((Get-FileHash -LiteralPath $reference).Hash -ine '6C6905577F167B578FEE194172CD7E49CB8B69D06D6D32E0B6F07D483F668B5F'){throw 'Frozen reference differs'}
$frozen=[IO.File]::ReadAllText($reference)|ConvertFrom-Json
$source=Join-Path $root 'source';$capture=Join-Path $root 'capture';$db=Join-Path $root 'db\sports2000'
New-Item -ItemType Directory -Path $source,$capture,(Join-Path $root 'db'),(Join-Path $capture 'temp')|Out-Null
foreach($f in $frozen.sourceFiles){$p=Join-Path (Join-Path $record 'assembled') $f.file;if((Get-FileHash -LiteralPath $p).Hash -ine $f.sha256){throw 'Source differs from sealed reference'};[IO.File]::WriteAllBytes((Join-Path $source $f.file),[IO.File]::ReadAllBytes($p))}
$ascii=[Text.Encoding]::ASCII
function Source([string]$name,[string]$text){[IO.File]::WriteAllText((Join-Path $source $name),$text.Replace("`r`n","`n"),$ascii)}
function Replace-One([string]$text,[string]$old,[string]$new){if(([regex]::Matches($text,[regex]::Escape($old))).Count -ne 1){throw 'Instrumentation anchor is not unique'};return $text.Replace($old,$new)}
$entity=[IO.File]::ReadAllText((Join-Path $source 'OrderEntity.p')).Replace("`r`n","`n")
$entity=Replace-One $entity 'RUN OrderSource.p PERSISTENT SET hSourceProc.' @'
/* Own negative control only; original normal path unchanged. */
IF ENTRY(2,SESSION:PARAMETER) = "noinit" THEN RETURN.
RUN OrderSource.p PERSISTENT SET hSourceProc.
LOG-MANAGER:WRITE-MESSAGE("RAGOBS|created|" + STRING(THIS-PROCEDURE) + "|" + STRING(hSourceProc),"RAGOBS").
'@
$entity=Replace-One $entity '  RUN fetchOrder IN hSourceProc (INPUT piOrderNum,' @'
  LOG-MANAGER:WRITE-MESSAGE("RAGOBS|before|" + STRING(THIS-PROCEDURE) + "|" + STRING(hSourceProc) + "|" + STRING(DATASET dsOrder:HANDLE),"RAGOBS").
  RUN fetchOrder IN hSourceProc (INPUT piOrderNum,
'@
$entity=Replace-One $entity '    INPUT-OUTPUT DATASET dsOrder BY-REFERENCE).' @'
    INPUT-OUTPUT DATASET dsOrder BY-REFERENCE).
  LOG-MANAGER:WRITE-MESSAGE("RAGOBS|after|" + STRING(THIS-PROCEDURE) + "|" + STRING(hSourceProc) + "|" + STRING(DATASET dsOrder:HANDLE),"RAGOBS").
'@
$entity+="`n"+@'
/* Own laboratory test hook, not part of the public application or RAG corpus. */
PROCEDURE qaReplaceSource:
 DEFINE INPUT PARAMETER replacement AS HANDLE NO-UNDO.
 hSourceProc = replacement.
END PROCEDURE.
'@
Source 'OrderEntity.p' $entity
$data=[IO.File]::ReadAllText((Join-Path $source 'OrderSource.p')).Replace("`r`n","`n")
$data=Replace-One $data '  DEFINE INPUT-OUTPUT PARAMETER DATASET    FOR dsOrder.' @'
  DEFINE INPUT-OUTPUT PARAMETER DATASET    FOR dsOrder.
  LOG-MANAGER:WRITE-MESSAGE("RAGOBS|enter|" + STRING(SOURCE-PROCEDURE) + "|" + STRING(THIS-PROCEDURE) + "|" + STRING(DATASET dsOrder:HANDLE),"RAGOBS").
'@
Source 'OrderSource.p' $data
if($SchemaMap){
 $entity=Replace-One $entity 'DEFINE VARIABLE hDataSet' "DEFINE VARIABLE qaSequence AS INTEGER NO-UNDO.`nDEFINE VARIABLE qaSchemaHandle AS HANDLE NO-UNDO.`nDEFINE VARIABLE hDataSet"
 $before='  LOG-MANAGER:WRITE-MESSAGE("RAGOBS|before|"'
 $entity=Replace-One $entity $before ("  qaSequence = qaSequence + 1.`n  qaSchemaHandle = DATASET dsOrder:HANDLE.`n  RUN qa-dataset-probe.p(INPUT qaSchemaHandle, INPUT ~qcaller~q, INPUT THIS-PROCEDURE, INPUT qaSequence).`n".Replace('~q','"')+$before)
 $data=Replace-One $data 'DEFINE QUERY qOrder' "DEFINE VARIABLE qaSequence AS INTEGER NO-UNDO.`nDEFINE VARIABLE qaSchemaHandle AS HANDLE NO-UNDO.`nDEFINE QUERY qOrder"
 $enter='  LOG-MANAGER:WRITE-MESSAGE("RAGOBS|enter|" + STRING(SOURCE-PROCEDURE) + "|" + STRING(THIS-PROCEDURE) + "|" + STRING(DATASET dsOrder:HANDLE),"RAGOBS").'
 $data=Replace-One $data $enter ($enter+"`n  qaSequence = qaSequence + 1.`n  qaSchemaHandle = DATASET dsOrder:HANDLE.`n  RUN qa-dataset-probe.p(INPUT qaSchemaHandle, INPUT ~qcallee~q, INPUT THIS-PROCEDURE, INPUT qaSequence).".Replace('~q','"'))
 $data=Replace-One $data 'PROCEDURE fetchOrder:' ("qaSequence = qaSequence + 1.`nqaSchemaHandle = DATASET dsOrder:HANDLE.`nRUN qa-dataset-probe.p(INPUT qaSchemaHandle, INPUT ~qdefinition~q, INPUT THIS-PROCEDURE, INPUT qaSequence).`n`nPROCEDURE fetchOrder:".Replace('~q','"'))
 if($Callbacks){
  $data=Replace-One $data '  FOR EACH ttOline WHERE ttOline.OrderNum = ttOrder.OrderNum:' @'
  LOG-MANAGER:WRITE-MESSAGE("RAGCB|enter|" + STRING(THIS-PROCEDURE) + "|" + STRING(DATASET dsOrder:HANDLE) + "|" + STRING(ttOrder.OrderNum),"RAGCB").
  FOR EACH ttOline WHERE ttOline.OrderNum = ttOrder.OrderNum:
'@
  $data=Replace-One $data '    dTotal = dTotal + ttOline.ExtendedPrice.' @'
    dTotal = dTotal + ttOline.ExtendedPrice.
    LOG-MANAGER:WRITE-MESSAGE("RAGCB|term|" + STRING(THIS-PROCEDURE) + "|" + STRING(DATASET dsOrder:HANDLE) + "|" + STRING(ttOrder.OrderNum) + "|" + STRING(ttOline.OrderNum) + "|" + STRING(ttOline.LineNum) + "|" + STRING(ttOline.ExtendedPrice) + "|" + STRING(dTotal),"RAGCB").
'@
  $data=Replace-One $data '  ttOrder.OrderTotal = dTotal.' @'
  ttOrder.OrderTotal = dTotal.
  LOG-MANAGER:WRITE-MESSAGE("RAGCB|effect|" + STRING(THIS-PROCEDURE) + "|" + STRING(DATASET dsOrder:HANDLE) + "|" + STRING(ttOrder.OrderNum) + "|" + STRING(ttOrder.OrderTotal),"RAGCB").
'@
 }
 Source 'OrderEntity.p' $entity;Source 'OrderSource.p' $data
 Source 'qa-dataset-probe.p' ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'dataset-probe.p')))
}
Source 'qa-driver.p' @'
{dsOrderTT.i}
{dsOrder.i}
DEFINE VARIABLE ownerA AS HANDLE NO-UNDO.
DEFINE VARIABLE ownerB AS HANDLE NO-UNDO.
DEFINE VARIABLE childB AS HANDLE NO-UNDO.
DEFINE VARIABLE cursorHandle AS HANDLE NO-UNDO.
DEFINE VARIABLE requested AS INTEGER NO-UNDO.
DEFINE VARIABLE scenario AS CHARACTER NO-UNDO.
DEFINE VARIABLE rowsReturned AS INTEGER NO-UNDO.
DEFINE VARIABLE totalReturned AS DECIMAL NO-UNDO.
ASSIGN requested = INTEGER(ENTRY(1,SESSION:PARAMETER)) scenario = ENTRY(2,SESSION:PARAMETER).
OUTPUT TO VALUE("markers-" + scenario + ".txt").
PUT UNFORMATTED "PROVERSION=" PROVERSION SKIP "PROPATH=" PROPATH SKIP "NUM-DBS=" NUM-DBS SKIP
 "CALLER-DATASET=" STRING(DATASET dsOrder:HANDLE) SKIP.
RUN OrderEntity.p PERSISTENT SET ownerA.
IF scenario = "instances" OR scenario = "reassign" THEN DO:
 RUN OrderEntity.p PERSISTENT SET ownerB.
 PUT UNFORMATTED "DISTINCT-OWNERS=" (ownerA <> ownerB) SKIP.
END.
IF scenario = "reassign" THEN DO:
 cursorHandle = SESSION:FIRST-PROCEDURE.
 DO WHILE VALID-HANDLE(cursorHandle):
  IF cursorHandle:INSTANTIATING-PROCEDURE = ownerB AND INDEX(cursorHandle:FILE-NAME,"OrderSource.p") > 0 THEN childB = cursorHandle.
  cursorHandle = cursorHandle:NEXT-SIBLING.
 END.
 IF NOT VALID-HANDLE(childB) THEN RETURN ERROR "No native source instance for ownerB".
 RUN qaReplaceSource IN ownerA(INPUT childB).
END.
IF scenario = "copyrequest" THEN
 RUN fetchOrder IN ownerA(INPUT requested, OUTPUT DATASET dsOrder BY-REFERENCE) NO-ERROR.
ELSE RUN fetchOrder IN ownerA(INPUT requested, OUTPUT DATASET dsOrder) NO-ERROR.
FOR EACH ttOrder: totalReturned = ttOrder.OrderTotal. END.
FOR EACH ttOline: rowsReturned = rowsReturned + 1. END.
PUT UNFORMATTED "ROWS=" rowsReturned SKIP "TOTAL=" totalReturned SKIP.
IF scenario = "instances" THEN DO:
 RUN fetchOrder IN ownerB(INPUT 2, OUTPUT DATASET dsOrder).
 RUN fetchOrder IN ownerA(INPUT 1, OUTPUT DATASET dsOrder).
END.
PUT UNFORMATTED "END-NUM-DBS=" NUM-DBS SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
/* Process termination releases test instances; no database changes are made. */
QUIT.
'@
Source 'qa-compile.p' @'
DEFINE VARIABLE file AS CHARACTER NO-UNDO.
DEFINE VARIABLE indexValue AS INTEGER NO-UNDO.
DEFINE VARIABLE issue AS INTEGER NO-UNDO.
OUTPUT TO "compile.txt".
DO indexValue = 1 TO 3:
 file = ENTRY(indexValue,"OrderSource.p,OrderEntity.p,qa-driver.p").
 COMPILE VALUE(file) SAVE INTO "." XREF VALUE(file + ".xref") PREPROCESS VALUE(file + ".pre") DEBUG-LIST VALUE(file + ".debug") NO-ERROR.
 PUT UNFORMATTED file "|ERROR=" COMPILER:ERROR SKIP.
 IF COMPILER:ERROR THEN DO:
  DO issue = 1 TO ERROR-STATUS:NUM-MESSAGES: PUT UNFORMATTED ERROR-STATUS:GET-MESSAGE(issue) SKIP. END.
  OUTPUT CLOSE. QUIT.
 END.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE. QUIT.
'@
if($SchemaMap){$compile=[IO.File]::ReadAllText((Join-Path $source 'qa-compile.p'));$compile=$compile.Replace('1 TO 3:','1 TO 4:').Replace('OrderSource.p,OrderEntity.p,qa-driver.p','OrderSource.p,OrderEntity.p,qa-driver.p,qa-dataset-probe.p');Source 'qa-compile.p' $compile}
if($SchemaMap){foreach($variant in @('integer','character','extent')){
 $type=if($variant -eq 'character'){'CHARACTER'}elseif($variant -eq 'extent'){'INTEGER EXTENT 2'}else{'INTEGER'}
 $program=@'
/* Own native negative control: same names, different type/extent; no rows. */
DEFINE TEMP-TABLE sample NO-UNDO FIELD Code AS FIELD_TYPE.
DEFINE DATASET dsSample FOR sample.
DEFINE VARIABLE ok AS LOGICAL NO-UNDO.
ok = DATASET dsSample:WRITE-XMLSCHEMA("FILE","control-VARIANT.xsd",FALSE,"UTF-8").
OUTPUT TO "control-VARIANT.txt".
PUT UNFORMATTED "SCHEMA=" ok SKIP "NUM-DBS=" NUM-DBS SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE. QUIT.
'@
 Source ('qa-schema-'+$variant+'.p') ($program.Replace('FIELD_TYPE',$type).Replace('VARIANT',$variant))
}}
$pf=Join-Path $capture 'isolated.pf';$ini=Join-Path $capture 'isolated.ini';[IO.File]::WriteAllText($pf,'-cpinternal ISO8859-1 -cpstream ISO8859-1 -cpcoll Basic -cpcase Basic',$ascii)
$propath="$source,$capture,$dlc\tty,$dlc\tty\netlib.pl";$settings=@("DLC=$dlc","PROMSGS=$dlc\promsgs","PROCFG=$dlc\progress.cfg","PROSTARTUP=$pf","PROPATH=$propath");[IO.File]::WriteAllLines($ini,@('[Startup]')+$settings+@('[WinChar Startup]')+$settings,$ascii)
$receipt=[ordered]@{version='prodataset-instrumented-lab/1';root=$root;source='installed Sports2000';instrumented=$true;testHooks=$true;oracleSha256=(Get-FileHash -LiteralPath $reference).Hash.ToLowerInvariant();exeSha256=(Get-FileHash -LiteralPath $exe).Hash.ToLowerInvariant();fileVersion=(Get-Item -LiteralPath $exe).VersionInfo.FileVersion;processes=@();live5079Touched=$false;acceptsF2=$false}
if($SchemaMap){$receipt.version='prodataset-instrumented-lab/2'}
if($Callbacks){$receipt.version='prodataset-instrumented-lab/3'}
function Save {$receipt|ConvertTo-Json -Depth 10|Set-Content -LiteralPath (Join-Path $root 'receipt.json') -Encoding utf8}
function Invoke-Owned([string]$label,[string]$binary,[string[]]$effective){
 $psi=[Diagnostics.ProcessStartInfo]::new($binary);$psi.WorkingDirectory=$capture;$psi.UseShellExecute=$false;$psi.CreateNoWindow=$true;$psi.WindowStyle='Hidden';$psi.RedirectStandardOutput=$true;$psi.RedirectStandardError=$true
 foreach($k in @($psi.Environment.Keys)){if($k -match '^(PRO|DLC$)'){[void]$psi.Environment.Remove($k)}}
 foreach($pair in @{DLC=$dlc;PROMSGS="$dlc\promsgs";PROCFG="$dlc\progress.cfg";PROSTARTUP=$pf;PROPATH=$propath}.GetEnumerator()){$psi.Environment[$pair.Key]=$pair.Value}
 foreach($arg in $effective){$psi.ArgumentList.Add($arg)};$p=[Diagnostics.Process]::new();$p.StartInfo=$psi;$child=$null;$exit=$null
 try{$null=$p.Start();$child=$p.Id;$stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync();if(-not $p.WaitForExit(30000)){throw 'Native deadline'};$exit=$p.ExitCode;[IO.File]::WriteAllText((Join-Path $capture ($label+'.stdout')),$stdout.GetAwaiter().GetResult());[IO.File]::WriteAllText((Join-Path $capture ($label+'.stderr')),$stderr.GetAwaiter().GetResult());if($exit -ne 0){throw 'Native failed'}}
 finally{if($child -and -not $p.HasExited){$p.Kill();$p.WaitForExit()};$receipt.processes+=@([ordered]@{label=$label;pid=$child;exit=$exit;closed=($child -and $p.HasExited);arguments=$effective});Save;$p.Dispose()}
}
try {
 Invoke-Owned 'copy' $dbutil @('procopy',(Join-Path $dlc 'sports2000'),$db)
 $common=@('-b','-basekey','INI','-ininame',$ini,'-pf',$pf,'-T',(Join-Path $capture 'temp'),'-db',$db,'-ld','sports2000','-RO','-1')
 Invoke-Owned 'compile' $exe ($common+@('-p',(Join-Path $source 'qa-compile.p')))
 if((Get-Content -LiteralPath (Join-Path $capture 'compile.txt')) -notcontains 'COMPLETE=YES'){throw 'Native compile failed'}
 if($SchemaMap){foreach($variant in @('integer','character','extent')){Invoke-Owned ('schema'+$variant) $exe ($common+@('-p',('qa-schema-'+$variant+'.p')));if((Get-Content -LiteralPath (Join-Path $capture ('control-'+$variant+'.txt'))) -notcontains 'SCHEMA=yes'){throw 'Schema control failed'}}}
 foreach($case in @('normal','second','absent','instances','reassign','noinit','copyrequest')){
  $order=switch($case){'second'{2};'absent'{99999999};default{1}}
  Invoke-Owned $case $exe ($common+@('-p','qa-driver.r','-param',($order.ToString()+','+$case),'-clientlog',(Join-Path $capture ($case+'.trace.log')),'-logginglevel','3','-logentrytypes','4GLTrace:3,4GLMessages'))
  if((Get-Content -LiteralPath (Join-Path $capture ('markers-'+$case+'.txt'))) -notcontains 'COMPLETE=YES'){throw 'Incomplete native scenario'}
 }
 $receipt['status']='Captured';Save
}catch{$receipt['status']='Failed';$receipt['error']=$_.Exception.Message;Save;throw}
Get-ChildItem -LiteralPath $source,$capture -File -Recurse|ForEach-Object {[ordered]@{file=[IO.Path]::GetRelativePath($root,$_.FullName);sha256=(Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant()}}|ConvertTo-Json -Depth 4|Set-Content -LiteralPath (Join-Path $root 'hashes.json') -Encoding utf8
'Captured actual instrumented ProDataSet and seven controls; native children closed. Not semantic acceptance.'
