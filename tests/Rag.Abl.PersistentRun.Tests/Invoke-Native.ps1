param([Parameter(Mandatory=$true)][string]$InstallationRoot,[Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath($OutputDirectory);$dlc=[IO.Path]::GetFullPath($InstallationRoot);$exe=Join-Path $dlc 'bin\_progres.exe'
if(-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $root.StartsWith('\\') -or (Test-Path -LiteralPath $root)){throw 'Fresh absolute local output required'}
if((Get-FileHash -LiteralPath $exe).Hash -ine '42220641518B1EF139A2A9B47231AA1DA3AF197197305D23199AFDD5FCFF8A96'){throw 'Unexpected AVM'}
New-Item -ItemType Directory -Path $root,(Join-Path $root 'temp')|Out-Null
$ascii=[Text.Encoding]::ASCII
function Source([string]$name,[string]$text){[IO.File]::WriteAllText((Join-Path $root $name),$text,$ascii)}
Source 'alpha.p' @'
PROCEDURE identify:
 DEFINE INPUT PARAMETER callerHandle AS HANDLE NO-UNDO.
 DEFINE OUTPUT PARAMETER sameHandle AS LOGICAL NO-UNDO.
 DEFINE OUTPUT PARAMETER marker AS CHARACTER NO-UNDO.
 ASSIGN sameHandle = (THIS-PROCEDURE = callerHandle) marker = "alpha".
END PROCEDURE.
'@
Source 'beta.p' (([IO.File]::ReadAllText((Join-Path $root 'alpha.p'))).Replace('"alpha"','"beta"'))
Source 'replace.p' @'
DEFINE INPUT-OUTPUT PARAMETER received AS HANDLE NO-UNDO.
RUN "beta.p" PERSISTENT SET received.
'@
foreach($case in @('positive','reassigned','escaped')){
 $middle=switch($case){'reassigned' {'RUN "beta.p" PERSISTENT SET otherHandle.\nhandleValue = otherHandle.'};'escaped' {'RUN "replace.p" (INPUT-OUTPUT handleValue).'};default{''}}
 Source ($case+'.p') (@'
DEFINE VARIABLE handleValue AS HANDLE NO-UNDO.
DEFINE VARIABLE firstHandle AS HANDLE NO-UNDO.
DEFINE VARIABLE otherHandle AS HANDLE NO-UNDO.
DEFINE VARIABLE sameHandle AS LOGICAL NO-UNDO.
DEFINE VARIABLE marker AS CHARACTER NO-UNDO.
RUN "alpha.p" PERSISTENT SET handleValue.
firstHandle = handleValue.
MIDDLE
RUN identify IN handleValue (INPUT handleValue, OUTPUT sameHandle, OUTPUT marker).
OUTPUT TO "CASE.txt".
PUT UNFORMATTED "OPSYS=" OPSYS SKIP "PROVERSION=" PROVERSION SKIP "NUM-DBS=" NUM-DBS SKIP
 "SAME-DURING-CALL=" sameHandle SKIP "MARKER=" marker SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
IF VALID-HANDLE(handleValue) THEN DELETE PROCEDURE handleValue.
IF VALID-HANDLE(firstHandle) THEN DELETE PROCEDURE firstHandle.
'@).Replace('MIDDLE',$middle.Replace('\n',"`n")).Replace('CASE',$case)
}
Source 'shape.i' "DEFINE TEMP-TABLE ownRow NO-UNDO FIELD Id AS INTEGER.`nDEFINE DATASET ownSet FOR ownRow.`n"
Source 'dataset-fetch.p' @'
{shape.i}
DEFINE INPUT PARAMETER callerData AS HANDLE NO-UNDO.
DEFINE OUTPUT PARAMETER DATASET FOR ownSet BY-VALUE.
DEFINE OUTPUT PARAMETER sameData AS LOGICAL NO-UNDO.
CREATE ownRow.
ASSIGN ownRow.Id = 17 sameData = (DATASET ownSet:HANDLE = callerData).
'@
Source 'dataset.p' @'
{shape.i}
DEFINE VARIABLE sameData AS LOGICAL NO-UNDO.
DEFINE VARIABLE rowsReturned AS INTEGER NO-UNDO.
DEFINE VARIABLE idReturned AS INTEGER NO-UNDO.
DEFINE VARIABLE callerData AS HANDLE NO-UNDO.
callerData = DATASET ownSet:HANDLE.
RUN "dataset-fetch.p" (INPUT callerData, OUTPUT DATASET ownSet, OUTPUT sameData).
FOR EACH ownRow: ASSIGN rowsReturned = rowsReturned + 1 idReturned = ownRow.Id. END.
OUTPUT TO "dataset.txt".
PUT UNFORMATTED "OPSYS=" OPSYS SKIP "PROVERSION=" PROVERSION SKIP "NUM-DBS=" NUM-DBS SKIP
 "SAME-DATA-DURING-CALL=" sameData SKIP "ROWS=" rowsReturned SKIP "ID=" idReturned SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
'@
Source 'driver.p' @'
DEFINE VARIABLE issue AS INTEGER NO-UNDO.
COMPILE VALUE(SESSION:PARAMETER + ".p") PREPROCESS VALUE(SESSION:PARAMETER + ".pre")
 XREF VALUE(SESSION:PARAMETER + ".xref") DEBUG-LIST VALUE(SESSION:PARAMETER + ".debug") NO-ERROR.
IF COMPILER:ERROR THEN DO:
 OUTPUT TO VALUE(SESSION:PARAMETER + ".compile-errors").
 DO issue = 1 TO ERROR-STATUS:NUM-MESSAGES: PUT UNFORMATTED ERROR-STATUS:GET-MESSAGE(issue) SKIP. END.
 OUTPUT CLOSE.
 QUIT.
END.
RUN VALUE(SESSION:PARAMETER + ".p").
QUIT.
'@
$pf=Join-Path $root 'isolated.pf';Source 'isolated.pf' '-cpinternal ISO8859-1 -cpstream ISO8859-1 -cpcoll Basic'
$propath="$root,$dlc\tty,$dlc\tty\netlib.pl";$ini=Join-Path $root 'isolated.ini';$settings=@("DLC=$dlc","PROMSGS=$dlc\promsgs","PROCFG=$dlc\progress.cfg","PROSTARTUP=$pf","PROPATH=$propath")
[IO.File]::WriteAllLines($ini,@('[Startup]')+$settings+@('[WinChar Startup]')+$settings,$ascii)
$receipt=[ordered]@{version='own-persistent-run-native/1';exeSha256=(Get-FileHash -LiteralPath $exe).Hash.ToLowerInvariant();fileVersion=(Get-Item -LiteralPath $exe).VersionInfo.FileVersion;noDatabase=$true;runs=@();acceptsF2=$false}
foreach($case in @('positive','reassigned','escaped','dataset')){
 $psi=[Diagnostics.ProcessStartInfo]::new($exe);$psi.WorkingDirectory=$root;$psi.UseShellExecute=$false;$psi.CreateNoWindow=$true;$psi.WindowStyle='Hidden';$psi.RedirectStandardOutput=$true;$psi.RedirectStandardError=$true
 foreach($k in @($psi.Environment.Keys)){if($k -match '^(PRO|DLC$)'){[void]$psi.Environment.Remove($k)}}
 foreach($pair in @{DLC=$dlc;PROMSGS="$dlc\promsgs";PROCFG="$dlc\progress.cfg";PROSTARTUP=$pf;PROPATH=$propath}.GetEnumerator()){$psi.Environment[$pair.Key]=$pair.Value}
 foreach($arg in @('-b','-basekey','INI','-ininame',$ini,'-pf',$pf,'-T',(Join-Path $root 'temp'),'-p',(Join-Path $root 'driver.p'),'-param',$case)){$psi.ArgumentList.Add($arg)}
 $p=[Diagnostics.Process]::new();$p.StartInfo=$psi;$child=$null;$exit=$null
 try{$null=$p.Start();$child=$p.Id;$stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync();if(-not $p.WaitForExit(30000)){throw 'Native deadline'};$exit=$p.ExitCode;[IO.File]::WriteAllText((Join-Path $root ($case+'.stdout')),$stdout.GetAwaiter().GetResult());[IO.File]::WriteAllText((Join-Path $root ($case+'.stderr')),$stderr.GetAwaiter().GetResult());if($exit -ne 0){throw 'Native failed'}}
 finally{if($child -and -not $p.HasExited){$p.Kill();$p.WaitForExit()};$receipt.runs+=@([ordered]@{case=$case;pid=$child;exit=$exit;closed=($child -and $p.HasExited)});$receipt|ConvertTo-Json -Depth 6|Set-Content (Join-Path $root 'receipt.json') -Encoding utf8;$p.Dispose()}
 $lines=Get-Content -LiteralPath (Join-Path $root ($case+'.txt'))
 if($lines -notcontains 'OPSYS=WIN32' -or $lines -notcontains 'NUM-DBS=0' -or $lines -notcontains 'COMPLETE=YES'){throw 'Native context incomplete'}
 if($case -eq 'dataset'){if($lines -notcontains 'SAME-DATA-DURING-CALL=no' -or $lines -notcontains 'ROWS=1' -or $lines -notcontains 'ID=17'){throw 'Dataset copy not confirmed'}}
 else{$marker=if($case -eq 'positive'){'MARKER=alpha'}else{'MARKER=beta'};if($lines -notcontains 'SAME-DURING-CALL=yes' -or $lines -notcontains $marker){throw 'Handle contrast not confirmed'}}
}
$receipt['status']='Passed';$receipt|ConvertTo-Json -Depth 6|Set-Content (Join-Path $root 'receipt.json') -Encoding utf8
Get-ChildItem -LiteralPath $root -Recurse -File|Where-Object {$_.Name -ne 'hashes.json'}|ForEach-Object {[ordered]@{file=[IO.Path]::GetRelativePath($root,$_.FullName);sha256=(Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant()}}|ConvertTo-Json|Set-Content (Join-Path $root 'hashes.json') -Encoding utf8
'PASS four owned no-database native contrasts, processes closed'
