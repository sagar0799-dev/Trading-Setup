Write-Host "Starting AI Trading Operating System (ATOS)..." -ForegroundColor Cyan

$root = Split-Path -Parent $PSScriptRoot

Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$root\ai-services'; python -m uvicorn app.main:app --host 0.0.0.0 --port 8001"
Start-Process powershell -ArgumentList "-NoExit", "-Command", "`$env:ASPNETCORE_ENVIRONMENT='Development'; cd '$root\backend\src\ATOS.Api'; dotnet run --urls http://localhost:5000"
Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$root\frontend'; npm.cmd run dev"

Write-Host "ATOS Services Launching:" -ForegroundColor Green
Write-Host " - AI Services (FastAPI): http://localhost:8001/docs"
Write-Host " - Backend (.NET + SignalR): http://localhost:5000/swagger"
Write-Host " - Frontend (React Terminal): http://localhost:5173"
