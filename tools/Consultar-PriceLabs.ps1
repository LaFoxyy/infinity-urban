$ErrorActionPreference = 'Stop'
$priceLabsCredential = $null
$priceLabsHeaders = $null
try {
    Write-Host 'CONSULTA PRICELABS - nenhuma configuracao sera alterada.'
    Write-Host 'Na janela que abrir, cole o token do email no campo Senha.'
    Write-Host 'Nao use a senha da sua conta PriceLabs.'
    $priceLabsCredential = Get-Credential -UserName 'infinity_urban' -Message 'Cole o X-Integration-Token recebido por email no campo Senha. Nao e a senha da conta PriceLabs.'
    if ($null -eq $priceLabsCredential) {
        Write-Host 'Consulta cancelada.'
        return
    }
    $priceLabsHeaders = @{
        'X-INTEGRATION-NAME' = 'infinity_urban'
        'X-INTEGRATION-TOKEN' = $priceLabsCredential.GetNetworkCredential().Password
    }
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $priceLabsResult = Invoke-RestMethod -Method Get -Uri 'https://api.pricelabs.co/v2/integration/api/integration' -Headers $priceLabsHeaders -TimeoutSec 30 -MaximumRedirection 0
    Write-Host ''
    Write-Host 'RESPOSTA DA CONSULTA:' -ForegroundColor Green
    $priceLabsResult | ConvertTo-Json -Depth 10 | Write-Host
    Write-Host ''
    Write-Host 'Nenhum preco, apartamento ou configuracao foi alterado.'
} catch {
    Write-Host ''
    Write-Host 'Nao foi possivel concluir a consulta.' -ForegroundColor Red
    $priceLabsStatus = $null
    if ($null -ne $_.Exception.Response) { $priceLabsStatus = [int]$_.Exception.Response.StatusCode }
    if ($null -ne $priceLabsStatus) {
        Write-Host ('HTTP ' + $priceLabsStatus)
    } else {
        Write-Host 'A conexao falhou ou expirou. Confira a internet e tente novamente.'
    }
    Write-Host 'Nenhuma credencial foi salva em arquivo.'
} finally {
    if ($null -ne $priceLabsHeaders) { $priceLabsHeaders.Clear() }
    $priceLabsCredential = $null
}
