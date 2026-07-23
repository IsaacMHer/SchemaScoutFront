# SchemaScout Docker Setup

Esta guía documenta la configuración de Docker para SchemaScout, incluyendo el API .NET 8, frontend React, PostgreSQL y nginx.

## Estructura de Archivos

```
SchemaScout/
├── Dockerfile.api          # Multi-stage build para API .NET 8
├── Dockerfile.frontend     # Multi-stage build para React + Vite
├── docker-compose.yml      # Orquestación de servicios
├── nginx.conf              # Configuración de nginx para servir frontend
├── .env.example            # Variables de entorno (plantilla)
└── DOCKER_SETUP.md         # Esta guía
```

## Configuración Inicial

### 1. Crear archivo .env

```bash
cp .env.example .env
```

Edita `.env` según tu entorno. Las variables clave son:

- `DB_PASSWORD`: Contraseña de PostgreSQL (cámbiala en producción)
- `JWT_SECRET`: Clave de firma para JWT (generada con `openssl rand -base64 32`)
- `ALLOWED_ORIGINS`: Dominios permitidos para CORS
- `ASPNETCORE_ENVIRONMENT`: Development, Staging, o Production

### 2. Considerar el TargetFramework

El proyecto actual usa `net8.0-windows` en `SchemaScout.WebApi.csproj`. Para deployments en Linux/Docker:

```xml
<!-- Cambiar de: -->
<TargetFramework>net8.0-windows</TargetFramework>

<!-- A: -->
<TargetFramework>net8.0</TargetFramework>
```

También remover la dependencia de DPAPI (si aplica) que es específica de Windows.

## Uso

### Desarrollo

Inicia todos los servicios en modo desarrollo:

```bash
docker-compose --profile dev up --build
```

Servicios disponibles:
- **API**: http://localhost:8080
- **Frontend**: http://localhost:3000
- **PostgreSQL**: localhost:5432

Para logs en tiempo real:

```bash
docker-compose logs -f api
docker-compose logs -f frontend
docker-compose logs -f db
```

### Producción

Inicia servicios optimizados para producción:

```bash
docker-compose --profile prod up -d
```

Verifica el estado:

```bash
docker-compose ps
```

### Detener Servicios

```bash
# Detener sin eliminar volúmenes
docker-compose down

# Eliminar todo incluyendo volúmenes (CUIDADO: borra datos)
docker-compose down -v
```

## Healthchecks

Cada servicio incluye un healthcheck:

- **API**: Verifica endpoint `/health` (30s de intervalo)
- **Frontend**: Verifica respuesta HTTP en puerto 3000 (30s)
- **Database**: Verifica comando `pg_isready` (10s de intervalo)

Ver estado:

```bash
docker-compose ps
```

## Volúmenes

### Database

- **Nombre**: `db_data`
- **Ruta en host**: Manejado por Docker (automático)
- **Contenedor**: `/var/lib/postgresql/data`

Ver volúmenes:

```bash
docker volume ls
docker volume inspect schemascout_db_data
```

### Logs API

- **Ruta local**: `./logs/api` (creada automáticamente)
- **Contenedor**: `/app/logs`

## Networking

Servicio | Red Interna | Red Externa
---------|------------|------------
PostgreSQL | `db:5432` | `localhost:5432`
API | `api:8080` | `localhost:8080`
Frontend | `frontend:3000` | `localhost:3000`
Nginx | `frontend:3000` | `localhost:3000`

El frontend accede a la API internamente como `http://api:8080`, mientras que desde el navegador usa `http://localhost:8080` (o según `VITE_API_URL`).

## Configuración de Nginx

El archivo `nginx.conf` incluye:

- **Proxy a la API**: `/api/*` se redirige a `http://api:8080`
- **SPA Fallback**: Rutas no encontradas se sirven desde `index.html`
- **Caching**: Assets estáticos (JS, CSS, imágenes) con cache de 1 año
- **Seguridad**: Bloquea acceso a archivos ocultos y backups

## Desarrollo

Durante desarrollo puedes:

1. **Editar API C#**: Cambios se reflejan después de rebuild
2. **Editar Frontend**: Con volumen montado (modificar docker-compose si lo necesitas)
3. **Acceder a la DB**: Conectar con pgAdmin o herramienta preferida

```bash
# Conectar a PostgreSQL con psql
docker-compose exec db psql -U schemascout -d schemascout
```

## Troubleshooting

### Contenedor no inicia

```bash
# Ver logs detallados
docker-compose logs api
docker-compose logs frontend
docker-compose logs db

# Reiniciar servicio
docker-compose restart api
```

### Puerto ya en uso

```bash
# Cambiar puerto en .env
# API_PORT=9000
# FRONTEND_PORT=4000

# Luego recrear con docker-compose up
```

### Volumen de base de datos corrupto

```bash
# ADVERTENCIA: Esto elimina todos los datos
docker-compose down -v
docker-compose up
```

### API no conecta a base de datos

```bash
# Verificar que db está saludable
docker-compose ps

# Ver logs de base de datos
docker-compose logs db

# Asegurar que la cadena de conexión es correcta en .env
```

## Producción

### Consideraciones de Seguridad

1. **Cambiar todas las contraseñas** en `.env`
2. **Generar JWT_SECRET nuevo**:
   ```bash
   openssl rand -base64 32
   ```
3. **Usar HTTPS** (configurar nginx con certificados SSL)
4. **Actualizar ALLOWED_ORIGINS** con dominios reales
5. **Usar gestor de secretos** (no almacenar .env en repositorio)

### Scale Horizontal

Para múltiples instancias de API:

```yaml
api:
  deploy:
    replicas: 3
```

Requiere balanceador de carga externo (ej: Traefik, nginx, HAProxy).

## References

- [Docker Compose Documentation](https://docs.docker.com/compose/)
- [.NET 8 Docker Images](https://github.com/dotnet/dotnet-docker)
- [Nginx Documentation](https://nginx.org/en/docs/)
- [PostgreSQL Docker](https://hub.docker.com/_/postgres)
