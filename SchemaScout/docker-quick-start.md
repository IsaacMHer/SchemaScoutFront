# SchemaScout Docker Quick Start

## Prerequisites

- Docker Engine 20.10+
- Docker Compose 2.0+
- 4GB RAM (8GB recommended for development)
- 10GB disk space

## Quick Start (3 Steps)

### 1. Setup Environment

```bash
# Copy template to actual config
cp .env.example .env

# On Windows PowerShell:
.\docker-commands.ps1 -Command setup

# On Linux/macOS/Git Bash:
make setup
```

### 2. Build and Start

```bash
# Windows PowerShell
.\docker-commands.ps1 -Command dev

# Linux/macOS/Git Bash
make dev
```

### 3. Access Services

| Service | URL | Purpose |
|---------|-----|---------|
| Frontend | http://localhost:3000 | React application |
| API | http://localhost:8080 | .NET 8 REST API |
| Database | localhost:5432 | PostgreSQL |

## Useful Commands

### Windows PowerShell

```powershell
# View logs
.\docker-commands.ps1 -Command logs -Args "api"

# Check status
.\docker-commands.ps1 -Command ps

# Connect to database
.\docker-commands.ps1 -Command shell-db

# Restart a service
.\docker-commands.ps1 -Command restart -Args "api"

# Stop without deleting data
.\docker-commands.ps1 -Command down

# Stop and delete everything (CAREFUL!)
.\docker-commands.ps1 -Command clean
```

### Linux/macOS/Git Bash

```bash
# View logs
make logs SERVICE=api

# Check status
make ps

# Connect to database
make shell-db

# Restart a service
make restart SERVICE=api

# Stop without deleting data
make down

# Stop and delete everything (CAREFUL!)
make clean
```

## Environment Variables

Edit `.env` to customize:

```env
# Database
DB_USER=schemascout
DB_PASSWORD=password
DB_NAME=schemascout

# API
ASPNETCORE_ENVIRONMENT=Production
API_PORT=8080

# Frontend
FRONTEND_PORT=3000
VITE_API_URL=http://localhost:8080

# Security
JWT_SECRET=your-secret-key
ALLOWED_ORIGINS=http://localhost:3000
```

## Development Workflow

### Make Changes to API

1. Edit C# code in `src/`
2. Rebuild container: `make dev` or rerun `.\docker-commands.ps1 -Command dev`
3. Restart API service: `make restart SERVICE=api`

### Make Changes to Frontend

1. Edit React code in `../FrontendSchema/src/`
2. Changes auto-reload if volume is mounted
3. Check browser at http://localhost:3000

### Database Changes

```bash
# Connect to PostgreSQL
make shell-db

# Run SQL commands
schemascout=# \dt  -- List tables
schemascout=# \q   -- Quit
```

## Troubleshooting

### Containers won't start

```bash
# Check logs
make logs SERVICE=api
make logs SERVICE=frontend
make logs SERVICE=db

# Ensure ports aren't in use
# Windows: netstat -ano | findstr :8080
# Linux: lsof -i :8080
```

### Can't connect to database

```bash
# Check if db is healthy
docker-compose ps

# Wait longer for startup (first time)
# Database needs ~30-40 seconds to initialize

# Check logs
make logs SERVICE=db
```

### Frontend shows "Cannot reach API"

```bash
# Verify API is running
curl http://localhost:8080/health

# Check nginx configuration
docker-compose logs SERVICE=frontend

# Verify VITE_API_URL in .env points to correct address
```

### "Port already in use"

```env
# In .env, change the external port:
API_PORT=9000
FRONTEND_PORT=4000
```

### Persistent data issues

```bash
# To delete all data and start fresh:
make clean

# To reset just database:
docker volume rm schemascout_db_data
make dev
```

## File Structure

```
SchemaScout/
├── Dockerfile.api              # API build configuration
├── Dockerfile.frontend         # Frontend build configuration
├── docker-compose.yml          # Main orchestration
├── docker-compose.dev.yml      # Dev overrides
├── nginx.conf                  # Nginx configuration
├── .env.example                # Config template (commit to repo)
├── .env                        # Actual config (DON'T commit)
├── .dockerignore               # Files to exclude from build
├── DOCKER_SETUP.md            # Detailed documentation
├── docker-quick-start.md       # This file
├── Makefile                    # Linux/macOS commands
├── docker-commands.ps1         # Windows PowerShell commands
└── scripts/
    └── init-db.sql             # Database initialization

../FrontendSchema/
└── Dockerfile.frontend (referenced from SchemaScout/Dockerfile.frontend)
```

## Important Notes

### Before Production

1. **Change all passwords** in `.env`
2. **Generate new JWT_SECRET**: `openssl rand -base64 32`
3. **Update ALLOWED_ORIGINS** with real domains
4. **Enable HTTPS** in nginx.conf
5. **Never commit `.env`** to version control
6. **Use secrets management** (Docker Secrets, HashiCorp Vault, etc.)

### TargetFramework Issue

Current project uses `net8.0-windows`. For Linux/Docker deployment, update:

```xml
<!-- SchemaScout.WebApi.csproj -->
<TargetFramework>net8.0</TargetFramework>  <!-- Remove -windows -->
```

Also remove Windows-specific dependencies (e.g., DPAPI for encryption).

## Performance Tips

- **First build**: Takes 3-5 minutes (downloads base images, restores packages)
- **Subsequent builds**: Much faster due to Docker layer caching
- **Volume mounts**: Can slow down on Windows/macOS; use `.dockerignore`
- **Database**: First startup takes ~30 seconds; subsequent starts are fast

## Next Steps

- Read [DOCKER_SETUP.md](DOCKER_SETUP.md) for detailed documentation
- Check [CLAUDE.md](../CLAUDE.md) for project architecture
- Review [nginx.conf](nginx.conf) to understand proxy configuration
- Set up IDE debugging (optional; requires additional configuration)

## Support

For issues:
1. Check logs: `make logs SERVICE=<service>`
2. Verify .env configuration
3. Ensure Docker daemon is running
4. Try full rebuild: `make clean && make dev`
5. Check Docker documentation at https://docs.docker.com
