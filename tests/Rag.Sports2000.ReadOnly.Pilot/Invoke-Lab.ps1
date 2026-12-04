param([Parameter(Mandatory=$true)][string]$Root,[Parameter(Mandatory=$true)][string]$InstallationRoot)
$ErrorActionPreference='Stop'
$labRoot=[IO.Path]::GetFullPath($Root)
if((Split-Path $labRoot -Parent) -ine ([IO.Path]::GetTempPath().TrimEnd('\')) -or (Split-Path $labRoot -Leaf) -notlike 'rag-sports-examples-*' -or (Test-Path -LiteralPath $labRoot)){throw 'Fresh owned Temp root required'}
if(-not [IO.Path]::IsPathFullyQualified($InstallationRoot) -or $InstallationRoot.StartsWith('\\')){throw 'Existing local installation required'}
$dlc=[IO.Path]::GetFullPath($InstallationRoot);$exe=Join-Path $dlc 'bin\_progres.exe';$dbutil=Join-Path $dlc 'bin\_dbutil.exe'
if((Get-FileHash $exe).Hash -ine '42220641518B1EF139A2A9B47231AA1DA3AF197197305D23199AFDD5FCFF8A96'){throw 'Unexpected AVM'}
$source=Join-Path $labRoot 'source';$capture=Join-Path $labRoot 'capture';$db=Join-Path $labRoot 'db\sports2000'
New-Item -ItemType Directory -Path $source,$capture,(Join-Path $source 'inc'),(Join-Path $labRoot 'db'),(Join-Path $capture 'temp') | Out-Null
$ascii=[Text.Encoding]::ASCII
function Source([string]$name,[string]$text){[IO.File]::WriteAllText((Join-Path $source $name),$text.Replace("`r`n","`n"),$ascii)}
Source 'inc\selection.i' @'
/* Constructed read-only laboratory fixture. Not a native application sample. */
IF SESSION:PARAMETER = "lines" THEN cTarget = "dynamic-lines.p".
ELSE IF SESSION:PARAMETER = "empty" THEN cTarget = "dynamic-empty.p".
ELSE RETURN ERROR "Unknown synthetic selector".
'@
Source 'main.p' @'
DEFINE VARIABLE cTarget AS CHARACTER NO-UNDO.
OUTPUT TO VALUE("markers-" + SESSION:PARAMETER + ".txt").
PUT UNFORMATTED "PROVERSION=" PROVERSION SKIP "PROPATH=" PROPATH SKIP
    "NUM-DBS=" NUM-DBS SKIP "DATABASE=" LDBNAME(1) SKIP.
{selection.i}
RUN static-orders.p.
RUN VALUE(cTarget).
PUT UNFORMATTED "END-NUM-DBS=" NUM-DBS SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
'@
Source 'static-orders.p' @'
DEFINE VARIABLE n AS INTEGER NO-UNDO.
FOR EACH Customer NO-LOCK WHERE Customer.CustNum = 1:
    FOR EACH Order OF Customer NO-LOCK:
        n = n + 1.
    END.
END.
PUT UNFORMATTED "ORDERS=" n SKIP.
'@
Source 'dynamic-lines.p' @'
DEFINE VARIABLE n AS INTEGER NO-UNDO.
FOR EACH Customer NO-LOCK WHERE Customer.CustNum = 1:
    FOR EACH Order OF Customer NO-LOCK:
        FOR EACH OrderLine OF Order NO-LOCK:
            n = n + 1.
        END.
    END.
END.
PUT UNFORMATTED "LINES=" n SKIP.
'@
Source 'dynamic-empty.p' @'
DEFINE VARIABLE n AS INTEGER NO-UNDO.
FOR EACH OrderLine NO-LOCK WHERE OrderLine.OrderNum = -1:
    n = n + 1.
END.
PUT UNFORMATTED "EMPTY=" n SKIP.
'@
Source 'reference.p' @'
/* Independent direct-query oracle: no include, facade or target procedure. */
DEFINE VARIABLE orders AS INTEGER NO-UNDO.
DEFINE VARIABLE lines AS INTEGER NO-UNDO.
DEFINE VARIABLE emptyRows AS INTEGER NO-UNDO.
DEFINE BUFFER metaFile FOR _File.
DEFINE BUFFER metaField FOR _Field.
FOR EACH Order NO-LOCK WHERE Order.CustNum = 1:
    orders = orders + 1.
    FOR EACH OrderLine NO-LOCK WHERE OrderLine.OrderNum = Order.OrderNum:
        lines = lines + 1.
    END.
END.
FOR EACH OrderLine NO-LOCK WHERE OrderLine.OrderNum = -1:
    emptyRows = emptyRows + 1.
END.
OUTPUT TO "reference.txt".
PUT UNFORMATTED "PROVERSION=" PROVERSION SKIP "NUM-DBS=" NUM-DBS SKIP
    "ORDERS=" orders SKIP "LINES=" lines SKIP "EMPTY=" emptyRows SKIP.
FOR EACH metaFile NO-LOCK WHERE metaFile._File-Name = "Customer"
    OR metaFile._File-Name = "Order" OR metaFile._File-Name = "OrderLine":
    FOR EACH metaField NO-LOCK OF metaFile:
        IF LOOKUP(metaField._Field-Name,"CustNum,OrderNum,LineNum,Qty,ItemNum") > 0 THEN
            PUT UNFORMATTED "FIELD|" metaFile._File-Name "|" metaField._Field-Name "|" metaField._Data-Type SKIP.
    END.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
'@
Source 'compile.p' @'
DEFINE VARIABLE i AS INTEGER NO-UNDO.
DEFINE VARIABLE c AS CHARACTER NO-UNDO.
OUTPUT TO "compile.txt".
DO i = 1 TO 6:
    c = ENTRY(i,"main.p,static-orders.p,dynamic-lines.p,dynamic-empty.p,reference.p,probe.p").
    COMPILE VALUE(c) SAVE INTO "." XREF VALUE(c + ".xref") PREPROCESS VALUE(c + ".pre") DEBUG-LIST VALUE(c + ".debug") NO-ERROR.
    PUT UNFORMATTED c "|ERROR=" COMPILER:ERROR SKIP.
    IF COMPILER:ERROR THEN DO:
        PUT UNFORMATTED ERROR-STATUS:GET-MESSAGE(1) SKIP.
        OUTPUT CLOSE.
        QUIT.
    END.
END.
PUT UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
'@
Source 'probe.p' @'
/* Dynamic read-only QryInfo companion, source anchor remains literal. */
DEFINE VARIABLE hb AS HANDLE NO-UNDO.
DEFINE VARIABLE hq AS HANDLE NO-UNDO.
DEFINE VARIABLE ok AS LOGICAL NO-UNDO.
CREATE BUFFER hb FOR TABLE "Order".
CREATE QUERY hq.
hq:SET-BUFFERS(hb).
ok = hq:QUERY-PREPARE("FOR EACH Order NO-LOCK WHERE Order.CustNum = 1").
ok = hq:QUERY-OPEN().
DO WHILE hq:GET-NEXT():
END.
ok = hq:QUERY-CLOSE().
DELETE OBJECT hq.
DELETE OBJECT hb.
'@
$pf=Join-Path $capture 'isolated.pf';$ini=Join-Path $capture 'isolated.ini'
[IO.File]::WriteAllLines($pf,@('-cpinternal ISO8859-1','-cpstream ISO8859-1','-cpcoll Basic','-cpcase Basic'),$ascii)
$nativePropath="$source,$source\inc,$capture,$dlc\tty,$dlc\tty\netlib.pl"
$settings=@("DLC=$dlc","PROMSGS=$dlc\promsgs","PROCFG=$dlc\progress.cfg","PROSTARTUP=$pf","PROPATH=$nativePropath")
[IO.File]::WriteAllLines($ini,@('[Startup]')+$settings+@('[WinChar Startup]')+$settings,$ascii)
$receipt=[ordered]@{version='sports-examples-lab/1';root=$labRoot;source='installed Sports2000';programs='constructed read-only adaptations; no copied business code';exeSha256=(Get-FileHash $exe).Hash;fileVersion=(Get-Item $exe).VersionInfo.FileVersion;nativePropath=$nativePropath;processes=@();live5079Touched=$false;acceptsF2=$false}
function Save { $receipt | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $labRoot 'receipt.json') -Encoding utf8 }
function Invoke-Owned([string]$label,[string]$binary,[string[]]$effective){
    $psi=[Diagnostics.ProcessStartInfo]::new($binary);$psi.WorkingDirectory=$capture;$psi.UseShellExecute=$false;$psi.CreateNoWindow=$true;$psi.WindowStyle='Hidden';$psi.RedirectStandardOutput=$true;$psi.RedirectStandardError=$true
    foreach($key in @($psi.Environment.Keys)){if($key -match '^(PRO|DLC$)'){$null=$psi.Environment.Remove($key)}}
    foreach($pair in @{DLC=$dlc;PROMSGS="$dlc\promsgs";PROCFG="$dlc\progress.cfg";PROSTARTUP=$pf;PROPATH=$nativePropath}.GetEnumerator()){$psi.Environment[$pair.Key]=$pair.Value}
    foreach($arg in $effective){$psi.ArgumentList.Add($arg)}
    $p=[Diagnostics.Process]::new();$p.StartInfo=$psi;$childPid=$null;$exitCode=$null
    try{if(-not $p.Start()){throw 'No child'};$childPid=$p.Id;$out=$p.StandardOutput.ReadToEndAsync();$err=$p.StandardError.ReadToEndAsync();if(-not $p.WaitForExit(30000)){throw "Timeout $label"};$exitCode=$p.ExitCode;[IO.File]::WriteAllText((Join-Path $capture "$label.stdout"),$out.GetAwaiter().GetResult());[IO.File]::WriteAllText((Join-Path $capture "$label.stderr"),$err.GetAwaiter().GetResult());if($exitCode -ne 0){throw "Native exit $label"}}
    finally{if($childPid -and -not $p.HasExited){$p.Kill();$p.WaitForExit()};$receipt.processes+=@([ordered]@{label=$label;pid=$childPid;exit=$exitCode;closed=($childPid -and $p.HasExited);arguments=$effective});Save;$p.Dispose()}
}
try{
    Invoke-Owned 'copy' $dbutil @('procopy',"$dlc\sports2000",$db)
    $common=@('-b','-basekey','INI','-ininame',$ini,'-pf',$pf,'-T',(Join-Path $capture 'temp'),'-db',$db,'-ld','sports2000','-RO','-1')
    Invoke-Owned 'compile' $exe ($common+@('-p',(Join-Path $source 'compile.p')))
    if((Get-Content (Join-Path $capture 'compile.txt')) -notcontains 'COMPLETE=YES'){throw 'Compile failed; diagnostic preserved'}
    foreach($case in @('lines','empty')){Invoke-Owned $case $exe ($common+@('-p','main.p','-param',$case,'-clientlog',(Join-Path $capture "$case.trace.log"),'-logginglevel','3','-logentrytypes','4GLTrace:3,QryInfo:4,4GLMessages'));if((Get-Content (Join-Path $capture "markers-$case.txt")) -notcontains 'COMPLETE=YES'){throw "Incomplete $case"}}
    Invoke-Owned 'reference' $exe ($common+@('-p','reference.p'))
    Invoke-Owned 'probe' $exe ($common+@('-p','probe.r','-clientlog',(Join-Path $capture 'probe.trace.log'),'-logginglevel','3','-logentrytypes','4GLTrace:3,QryInfo:4,4GLMessages'))
    $oracle=Get-Content (Join-Path $capture 'reference.txt');$positive=Get-Content (Join-Path $capture 'markers-lines.txt');$negative=Get-Content (Join-Path $capture 'markers-empty.txt')
    foreach($key in @('ORDERS','LINES')){if(@($oracle | Where-Object {$_ -like "$key=*"}).Count -ne 1 -or ($oracle | Where-Object {$_ -like "$key=*"}) -cne ($positive | Where-Object {$_ -like "$key=*"})){throw "Direct oracle mismatch: $key"}}
    if($oracle -notcontains 'EMPTY=0' -or $negative -notcontains 'EMPTY=0' -or ($positive | Where-Object {$_ -like 'ORDERS=*'}) -cne ($negative | Where-Object {$_ -like 'ORDERS=*'})){throw 'Empty control mismatch'}
    $receipt.directOracleComparison='Passed';$receipt.emptyControl='Passed'
    $receipt.status='Passed';Save
}catch{$receipt.status='Failed';$receipt.error=$_.Exception.Message;Save;throw}
$hashes=Get-ChildItem $source,$capture -File -Recurse | ForEach-Object {[ordered]@{file=[IO.Path]::GetRelativePath($labRoot,$_.FullName);sha256=(Get-FileHash $_.FullName).Hash.ToLowerInvariant()}}
$hashes | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $labRoot 'hashes.json') -Encoding utf8
Write-Output $labRoot
