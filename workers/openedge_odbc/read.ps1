$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$reply = @{ contract='openedge-odbc-read/1'; bits=32; ok=$false; error='ProviderFailure' }
try {
    if ([Environment]::Is64BitProcess) { throw 'Expected the installed x86 driver host' }
    $inputText = [Console]::In.ReadToEnd()
    if ($inputText.Length -gt 131072) { throw 'Request exceeds budget' }
    $request = ConvertFrom-Json -InputObject $inputText
    if ($request.contract -cne 'openedge-odbc-read/1' -or $request.maxRows -lt 1 -or $request.maxRows -gt 10000 -or
        $request.maxBytes -lt 2 -or $request.maxBytes -gt 16777216 -or $request.timeout -lt 1 -or $request.timeout -gt 60 -or
        $request.sql -notmatch '^\s*SELECT ' -or $request.sql -match ';|--|/\*|\b(INTO|UPDATE|DELETE|INSERT|CREATE|DROP|ALTER|GRANT|REVOKE|EXEC|CALL)\b') { throw 'Invalid trusted command' }
    $builder = [Data.Odbc.OdbcConnectionStringBuilder]::new()
    $builder.Driver = 'Progress OpenEdge 11.7 Driver'
    $builder['HostName'] = [string]$request.host
    $builder['PortNumber'] = [string]$request.port
    $builder['Database'] = [string]$request.database
    $builder['UID'] = [string]$request.user
    $builder['PWD'] = [string]$request.password
    $builder['EncryptionMethod'] = '1'
    $builder['ValidateServerCertificate'] = '1'
    $builder['HostNameInCertificate'] = [string]$request.serverName
    $builder['TrustStore'] = [string]$request.trustStore
    $builder['LoginTimeout'] = [string]$request.timeout
    $connection = [Data.Odbc.OdbcConnection]::new($builder.ConnectionString)
    try {
        $connection.Open()
        $command = $connection.CreateCommand()
        try {
            $command.CommandText = [string]$request.sql
            $command.CommandTimeout = [int]$request.timeout
            foreach ($parameter in $request.parameters) {
                $kind = switch ($parameter.kind) { 'Integer' { [Data.Odbc.OdbcType]::BigInt } 'Text' { [Data.Odbc.OdbcType]::VarChar } 'Boolean' { [Data.Odbc.OdbcType]::Bit } default { throw 'Invalid parameter kind' } }
                $p = $command.Parameters.Add([string]$parameter.name, $kind)
                $p.Value = $parameter.value
            }
            $reader = $command.ExecuteReader([Data.CommandBehavior]::SequentialAccess)
            try {
                $rows = [Collections.Generic.List[object]]::new()
                $bytes = 2
                while ($reader.Read()) {
                    if ($rows.Count -ge $request.maxRows) { $reply.error='LimitExceeded'; throw 'Rows exceed budget' }
                    $row = [ordered]@{}
                    for ($i=0; $i -lt $reader.FieldCount; $i++) {
                        $value = $null
                        if (-not $reader.IsDBNull($i)) {
                            $value = $reader.GetValue($i)
                            if ($value -is [byte[]]) { throw 'Binary column unsupported' }
                            if ($value -is [DateTime]) { $value = $value.ToString('o') }
                            if ($value -is [string] -and $value.Length -gt $request.maxBytes) { $reply.error='LimitExceeded'; throw 'Cell exceeds budget' }
                            if ($value -isnot [string] -and $value -isnot [bool] -and $value -isnot [ValueType]) { throw 'Unsupported cell' }
                        }
                        $name = $reader.GetName($i)
                        if ($row.Contains($name)) { throw 'Duplicate column' }
                        $row[$name] = $value
                    }
                    $bytes += [Text.Encoding]::UTF8.GetByteCount((ConvertTo-Json -InputObject $row -Depth 8 -Compress)) + 1
                    if ($bytes -gt $request.maxBytes) { $reply.error='LimitExceeded'; throw 'Bytes exceed budget' }
                    $rows.Add($row)
                }
                $reply = @{contract='openedge-odbc-read/1'; bits=32; ok=$true; rows=@($rows.ToArray())}
            } finally { $reader.Dispose() }
        } finally { $command.Dispose() }
    } finally { $connection.Dispose() }
} catch {
    $exception = $_.Exception
    while ($exception.InnerException) { $exception = $exception.InnerException }
    if ($exception -is [Data.Odbc.OdbcException]) {
        foreach ($entry in $exception.Errors) {
            if ($entry.NativeError -in 7512,7677,-20228 -or $entry.SQLState -eq '42501') { $reply.error='PermissionDenied' }
            if ($entry.SQLState -in 'HYT00','HYT01') { $reply.error='TimedOut' }
        }
    }
    # Never return native messages: they can contain connection attributes or SQL.
}
[Console]::Out.Write((ConvertTo-Json -InputObject $reply -Compress -Depth 12))
