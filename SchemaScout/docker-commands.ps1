# SchemaScout Docker Commands Utility (PowerShell)
# Usage: .\docker-commands.ps1 -Command <command> [-Args <additional_args>]

param(
    [string]$Command = "help",
    [string[]]$Args
)

$ErrorActionPreference = "Stop"

function Show-Help {
    @"
SchemaScout Docker Commands

Usage:
  .\docker-commands.ps1 -Command <command> [options]

Commands:
  setup               Create .env file from .env.example
  dev                 Start development environment
  prod                Start production environment
  build               Build Docker images
  up                  Start all services
  down                Stop all services (keeps data)
  clean               Stop all services and remove volumes (DESTRUCTIVE)
  logs <service>      View logs (api, frontend, db)
  ps                  Show running containers
  restart <service>   Restart a service
  shell-db            Connect to PostgreSQL with psql
  health              Check health of all services
  test-api            Test API connectivity
  help                Show this message

Examples:
  .\docker-commands.ps1 -Command dev
  .\docker-commands.ps1 -Command logs -Args "api"
  .\docker-commands.ps1 -Command restart -Args "api"
"@
}

function Test-EnvFile {
    if (-not (Test-Path ".env")) {
        Write-Warning ".env file not found. Run: .\docker-commands.ps1 -Command setup"
        exit 1
    }
}

function Invoke-Setup {
    if (Test-Path ".env") {
        $response = Read-Host ".env already exists. Overwrite? (y/N)"
        if ($response -ne "y") {
            Write-Host "Setup cancelled"
            return
        }
    }

    Copy-Item ".env.example" ".env"
    Write-Host "✓ .env created. Edit it with your configuration." -ForegroundColor Green
    Write-Host "  Then run: .\docker-commands.ps1 -Command dev"
}

function Invoke-Dev {
    Test-EnvFile
    Write-Host "Starting development environment..." -ForegroundColor Cyan
    & docker-compose --profile dev up --build
}

function Invoke-Prod {
    Test-EnvFile
    Write-Host "Starting production environment..." -ForegroundColor Cyan
    & docker-compose --profile prod up -d
    Write-Host "✓ Production environment started" -ForegroundColor Green
    & docker-compose ps
}

function Invoke-Build {
    Write-Host "Building Docker images..." -ForegroundColor Cyan
    & docker-compose build --no-cache
}

function Invoke-Up {
    Test-EnvFile
    Write-Host "Starting all services..." -ForegroundColor Cyan
    & docker-compose up -d
    & docker-compose ps
}

function Invoke-Down {
    Write-Host "Stopping all services..." -ForegroundColor Yellow
    & docker-compose down
    Write-Host "✓ Services stopped (data preserved)" -ForegroundColor Green
}

function Invoke-Clean {
    Write-Host "WARNING: This will delete all containers and volumes!" -ForegroundColor Red
    $response = Read-Host "Continue? (y/N)"
    if ($response -ne "y") {
        Write-Host "Cancelled" -ForegroundColor Yellow
        return
    }

    Write-Host "Cleaning up..." -ForegroundColor Yellow
    & docker-compose down -v
    Write-Host "✓ Cleanup complete" -ForegroundColor Green
}

function Invoke-Logs {
    param([string]$Service = "")

    if ([string]::IsNullOrWhiteSpace($Service)) {
        Write-Host "Viewing logs for all services (Ctrl+C to stop)..." -ForegroundColor Cyan
        & docker-compose logs -f
    }
    else {
        Write-Host "Viewing logs for $Service..." -ForegroundColor Cyan
        & docker-compose logs -f $Service
    }
}

function Invoke-Ps {
    Write-Host "Running containers:" -ForegroundColor Cyan
    & docker-compose ps
}

function Invoke-Restart {
    param([string]$Service = "")

    if ([string]::IsNullOrWhiteSpace($Service)) {
        Write-Host "Service name required. Usage: .\docker-commands.ps1 -Command restart -Args 'api'"
        return
    }

    Write-Host "Restarting $Service..." -ForegroundColor Yellow
    & docker-compose restart $Service
    Write-Host "✓ $Service restarted" -ForegroundColor Green
}

function Invoke-ShellDb {
    Write-Host "Connecting to PostgreSQL..." -ForegroundColor Cyan
    & docker-compose exec db psql -U schemascout -d schemascout
}

function Invoke-Health {
    Write-Host "Checking health status..." -ForegroundColor Cyan
    $output = & docker-compose ps
    Write-Host $output

    Write-Host ""
    Write-Host "Service Health Summary:" -ForegroundColor Cyan
    $services = @("db", "api", "frontend")
    foreach ($service in $services) {
        try {
            $health = & docker-compose exec -T $service sh -c "exit 0" 2>&1
            Write-Host "  ✓ $service is running" -ForegroundColor Green
        }
        catch {
            Write-Host "  ✗ $service is not running" -ForegroundColor Red
        }
    }
}

function Invoke-TestApi {
    Write-Host "Testing API connectivity..." -ForegroundColor Cyan
    try {
        $response = Invoke-WebRequest -Uri "http://localhost:8080/health" -UseBasicParsing -ErrorAction Stop
        if ($response.StatusCode -eq 200) {
            Write-Host "✓ API is healthy" -ForegroundColor Green
            Write-Host "  Response: $($response.Content)" -ForegroundColor Gray
        }
    }
    catch {
        Write-Host "✗ API is not responding" -ForegroundColor Red
        Write-Host "  Error: $($_.Exception.Message)" -ForegroundColor Gray
        Write-Host "  Make sure API is running: .\docker-commands.ps1 -Command dev"
    }
}

# Main dispatcher
switch ($Command) {
    "setup" { Invoke-Setup }
    "dev" { Invoke-Dev }
    "prod" { Invoke-Prod }
    "build" { Invoke-Build }
    "up" { Invoke-Up }
    "down" { Invoke-Down }
    "clean" { Invoke-Clean }
    "logs" { Invoke-Logs -Service ($Args[0] -join " ") }
    "ps" { Invoke-Ps }
    "restart" { Invoke-Restart -Service ($Args[0] -join " ") }
    "shell-db" { Invoke-ShellDb }
    "health" { Invoke-Health }
    "test-api" { Invoke-TestApi }
    "help" { Show-Help }
    default {
        Write-Host "Unknown command: $Command" -ForegroundColor Red
        Write-Host ""
        Show-Help
        exit 1
    }
}
