# Starts a local Anvil chain, runs one demo scenario on it and stops the chain.
# Usage: demo/run-demo.ps1 [-Scenario synapse-drift] [-Port 8545] [more options of "pob demo run"]
param(
    [string]$Scenario = 'synapse-drift',
    [int]$Port = 8545,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$More = @()
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$rpc = "http://127.0.0.1:$Port"
$anvil = Start-Process anvil -ArgumentList '--port', $Port, '--hardfork', 'osaka', '--silent' -PassThru -WindowStyle Hidden
try {
    $ready = $false
    for ($i = 0; $i -lt 100 -and -not $ready; $i++) {
        try {
            Invoke-RestMethod -Uri $rpc -Method Post -ContentType 'application/json' -Body '{"jsonrpc":"2.0","id":1,"method":"eth_chainId","params":[]}' | Out-Null
            $ready = $true
        }
        catch {
            Start-Sleep -Milliseconds 100
        }
    }
    if (-not $ready) { throw "Anvil did not start on port $Port." }
    dotnet run --project (Join-Path $root 'src/Pob.Cli') -c Release -- demo run --scenario $Scenario --out (Join-Path $root "demo/out/$Scenario") --rpc $rpc @More
    exit $LASTEXITCODE
}
finally {
    if (-not $anvil.HasExited) { Stop-Process -Id $anvil.Id }
}
