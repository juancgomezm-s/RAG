param([Parameter(Mandatory=$true)][string]$InstallationRoot,[Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
if(-not [IO.Path]::IsPathFullyQualified($InstallationRoot) -or $InstallationRoot.StartsWith('\\')){throw 'Existing local installation required'}
$root=[IO.Path]::GetFullPath($OutputDirectory);$dlc=[IO.Path]::GetFullPath($InstallationRoot);$exe=Join-Path $dlc 'bin/_progres.exe'
if(-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $root.StartsWith('\\') -or (Test-Path -LiteralPath $root)){throw 'Fresh absolute local output required'}
if((Get-FileHash $exe).Hash -ine '42220641518B1EF139A2A9B47231AA1DA3AF197197305D23199AFDD5FCFF8A96'){throw 'Unexpected AVM'}
New-Item -ItemType Directory -Path $root | Out-Null
$receipt=[ordered]@{version='own-temp-table-identity/1';fileVersion=(Get-Item $exe).VersionInfo.FileVersion;exeSha256=(Get-FileHash $exe).Hash;processes=@();cases=@();databaseConnections=0;acceptsF2=$false}
function Save { $receipt | ConvertTo-Json -Depth 12 | Set-Content (Join-Path $root 'receipt.json') -Encoding utf8 }
$shape="DEFINE TEMP-TABLE ttNominal NO-UNDO`n FIELD KeyValue AS INTEGER`n FIELD Caption AS CHARACTER.`n"
$caller=@'
{shape.i}
DEFINE VARIABLE originalHandle AS HANDLE NO-UNDO.
DEFINE VARIABLE n AS INTEGER NO-UNDO.
CREATE ttNominal.
ASSIGN ttNominal.KeyValue = 1.
ASSIGN ttNominal.Caption = "before".
originalHandle = TEMP-TABLE ttNominal:HANDLE.
OUTPUT TO "result.txt".
PUT UNFORMATTED "VERSION=" PROVERSION SKIP "NUM-DBS=" NUM-DBS SKIP.
RUN callee.p (INPUT originalHandle, INPUT-OUTPUT TABLE ttNominal BY-REFERENCE).
PUT UNFORMATTED "CALLER-HANDLE-UNCHANGED=" (originalHandle = TEMP-TABLE ttNominal:HANDLE) SKIP.
FOR EACH ttNominal BY ttNominal.KeyValue:
 n = n + 1.
 PUT UNFORMATTED "ROW=" ttNominal.KeyValue "|" ttNominal.Caption SKIP.
END.
PUT UNFORMATTED "ROWS=" n SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
'@
$callee=@'
{shape.i}
DEFINE INPUT PARAMETER originalHandle AS HANDLE NO-UNDO.
DEFINE INPUT-OUTPUT PARAMETER TABLE FOR ttNominal{MODE}.
PUT UNFORMATTED "BOTH-HANDLES-VALID=" (VALID-HANDLE(originalHandle) AND VALID-HANDLE(TEMP-TABLE ttNominal:HANDLE)) SKIP
 "SAME-INSTANCE-DURING-CALL=" (originalHandle = TEMP-TABLE ttNominal:HANDLE) SKIP.
FIND FIRST ttNominal.
ASSIGN ttNominal.Caption = "changed".
CREATE ttNominal.
ASSIGN ttNominal.KeyValue = 2.
ASSIGN ttNominal.Caption = "added".
'@
$compile=@'
DEFINE VARIABLE f AS CHARACTER NO-UNDO.
DEFINE VARIABLE i AS INTEGER NO-UNDO.
DEFINE VARIABLE k AS INTEGER NO-UNDO.
OUTPUT TO "compile.txt".
DO i = 1 TO 2:
 f = ENTRY(i,"callee.p,caller.p").
 COMPILE VALUE(f) SAVE INTO "." XREF VALUE(f + ".xref") PREPROCESS VALUE(f + ".pre") DEBUG-LIST VALUE(f + ".debug") NO-ERROR.
 PUT UNFORMATTED f "|ERROR=" COMPILER:ERROR SKIP.
 DO k = 1 TO ERROR-STATUS:NUM-MESSAGES:
  PUT UNFORMATTED ERROR-STATUS:GET-MESSAGE(k) SKIP.
 END.
 IF COMPILER:ERROR THEN DO: OUTPUT CLOSE. QUIT. END.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
'@
try {
 foreach($case in @('shared','forced-copy')){
  $dir=Join-Path $root $case;$source=Join-Path $dir 'source';$capture=Join-Path $dir 'capture'
  New-Item -ItemType Directory -Path $source,$capture,(Join-Path $capture 'temp') | Out-Null
  $mode=if($case -eq 'forced-copy'){' BY-VALUE'}else{''}
  foreach($file in @{ 'shape.i'=$shape;'caller.p'=$caller;'callee.p'=$callee.Replace('{MODE}',$mode);'compile.p'=$compile }.GetEnumerator()){
   [IO.File]::WriteAllText((Join-Path $source $file.Key),$file.Value.Replace("`r`n","`n"),[Text.Encoding]::ASCII)
  }
  $pf=Join-Path $dir 'isolated.pf';$ini=Join-Path $dir 'isolated.ini';$propath="$source,$capture,$dlc\tty,$dlc\tty\netlib.pl"
  [IO.File]::WriteAllLines($pf,@('-cpinternal ISO8859-1','-cpstream ISO8859-1','-cpcoll Basic','-cpcase Basic'),[Text.Encoding]::ASCII)
  $settings=@("DLC=$dlc","PROMSGS=$dlc\promsgs","PROCFG=$dlc\progress.cfg","PROSTARTUP=$pf","PROPATH=$propath")
  [IO.File]::WriteAllLines($ini,@('[Startup]')+$settings+@('[WinChar Startup]')+$settings,[Text.Encoding]::ASCII)
  foreach($operation in @('compile','caller')){
   $effective=@('-b','-basekey','INI','-ininame',$ini,'-pf',$pf,'-T',(Join-Path $capture 'temp'),'-p',$(if($operation -eq 'compile'){Join-Path $source 'compile.p'}else{'caller.r'}))
   $psi=[Diagnostics.ProcessStartInfo]::new($exe);$psi.WorkingDirectory=$capture;$psi.UseShellExecute=$false;$psi.CreateNoWindow=$true;$psi.WindowStyle='Hidden';$psi.RedirectStandardOutput=$true;$psi.RedirectStandardError=$true
   foreach($key in @($psi.Environment.Keys)){if($key -match '^(PRO|DLC$)'){$null=$psi.Environment.Remove($key)}}
   foreach($pair in @{DLC=$dlc;PROMSGS="$dlc\promsgs";PROCFG="$dlc\progress.cfg";PROSTARTUP=$pf;PROPATH=$propath}.GetEnumerator()){$psi.Environment[$pair.Key]=$pair.Value}
   foreach($arg in $effective){$psi.ArgumentList.Add($arg)}
   $p=[Diagnostics.Process]::new();$p.StartInfo=$psi;$owned=$null
   try {if(-not $p.Start()){throw 'No native child'};$owned=$p.Id;$stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync();if(-not $p.WaitForExit(30000)){throw 'Native timeout'}
    [IO.File]::WriteAllText((Join-Path $capture ($operation+'.stdout')),$stdout.GetAwaiter().GetResult());[IO.File]::WriteAllText((Join-Path $capture ($operation+'.stderr')),$stderr.GetAwaiter().GetResult());if($p.ExitCode -ne 0){throw 'Native nonzero exit'}
   } finally {if($owned -and -not $p.HasExited){$p.Kill();$p.WaitForExit()};$receipt.processes+=@(@{case=$case;operation=$operation;pid=$owned;closed=($owned -and $p.HasExited);arguments=$effective});Save;$p.Dispose()}
   if($operation -eq 'compile' -and (Get-Content (Join-Path $capture 'compile.txt')) -notcontains 'COMPLETE=YES'){throw 'Compile failed; diagnostics preserved'}
  }
  $lines=Get-Content (Join-Path $capture 'result.txt')
  $expected=if($case -eq 'shared'){'SAME-INSTANCE-DURING-CALL=yes'}else{'SAME-INSTANCE-DURING-CALL=no'}
  if($lines -notcontains $expected -or $lines -notcontains 'BOTH-HANDLES-VALID=yes' -or $lines -notcontains 'CALLER-HANDLE-UNCHANGED=yes' -or $lines -notcontains 'NUM-DBS=0' -or $lines -notcontains 'ROWS=2' -or $lines -notcontains 'ROW=1|changed' -or $lines -notcontains 'ROW=2|added' -or $lines -notcontains 'COMPLETE=YES'){throw 'Identity/rows control failed'}
  $receipt.cases+=@(@{name=$case;identity=($case -eq 'shared');finalRows=2;propath=$propath});Save
 }
 $receipt.status='Passed';Save
}catch{$receipt.status='Failed';$receipt.error=$_.Exception.Message;Save;throw}
@(Get-ChildItem $root -File -Recurse | Where-Object {$_.Name -ne 'receipt.json'} | ForEach-Object {@{file=[IO.Path]::GetRelativePath($root,$_.FullName);sha256=(Get-FileHash $_.FullName).Hash.ToLowerInvariant()}}) | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $root 'hashes.json') -Encoding utf8
