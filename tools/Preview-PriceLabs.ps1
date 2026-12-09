$ErrorActionPreference = 'Stop'
$projectDirectory = Split-Path $PSScriptRoot -Parent
Push-Location -LiteralPath $projectDirectory
try {
    $env:URBAN_PORTAL_TEST_ROOT = Join-Path $projectDirectory 'src\InfinityUrban.Web'
    $previewDirectory = Join-Path $projectDirectory '.local\pricing-preview'
    & dotnet build 'tests/InfinityUrban.Checks/InfinityUrban.Checks.csproj' --nologo -o $previewDirectory -p:UseAppHost=false -p:StaticWebAssetsEnabled=false
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar a demonstracao.' }
    Write-Host ''
    Write-Host 'DEMONSTRACAO LOCAL: somente dados ficticios, sem integracoes reais.'
    Write-Host 'Abra http://localhost:5190/login e entre com:'
    Write-Host 'Email: test@example.com'
    Write-Host 'Senha: valid-test-password'
    Write-Host 'Depois, abra Precificacao no menu. Para encerrar, pressione Ctrl+C.'
    & dotnet (Join-Path $previewDirectory 'InfinityUrban.Checks.dll') --preview
    if ($LASTEXITCODE -ne 0) { throw 'A demonstracao foi encerrada ou a porta 5190 esta ocupada.' }
} finally {
    Pop-Location
}
