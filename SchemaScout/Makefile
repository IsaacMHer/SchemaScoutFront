.PHONY: help setup dev prod build up down clean logs ps restart shell-db health test-api

# Default target
help:
	@echo "SchemaScout Docker Commands"
	@echo ""
	@echo "Usage:"
	@echo "  make <command>"
	@echo ""
	@echo "Commands:"
	@echo "  setup               Create .env file from .env.example"
	@echo "  dev                 Start development environment"
	@echo "  prod                Start production environment"
	@echo "  build               Build Docker images"
	@echo "  up                  Start all services"
	@echo "  down                Stop all services (keeps data)"
	@echo "  clean               Stop all services and remove volumes (DESTRUCTIVE)"
	@echo "  logs SERVICE=api    View logs (api, frontend, db)"
	@echo "  ps                  Show running containers"
	@echo "  restart SERVICE=api Restart a service"
	@echo "  shell-db            Connect to PostgreSQL"
	@echo "  health              Check health of all services"
	@echo "  test-api            Test API connectivity"
	@echo ""
	@echo "Examples:"
	@echo "  make dev"
	@echo "  make logs SERVICE=api"
	@echo "  make restart SERVICE=frontend"

setup:
	@if [ -f .env ]; then \
		read -p ".env exists. Overwrite? (y/N) " -n 1 -r; \
		echo; \
		if [[ ! $$REPLY =~ ^[Yy]$$ ]]; then exit 1; fi; \
	fi
	cp .env.example .env
	@echo "✓ .env created. Edit it with your configuration."
	@echo "  Then run: make dev"

dev: check-env
	@echo "Starting development environment..."
	docker-compose --profile dev up --build

prod: check-env
	@echo "Starting production environment..."
	docker-compose --profile prod up -d
	@echo "✓ Production environment started"
	@make ps

build:
	@echo "Building Docker images..."
	docker-compose build --no-cache

up: check-env
	@echo "Starting all services..."
	docker-compose up -d
	@make ps

down:
	@echo "Stopping all services..."
	docker-compose down
	@echo "✓ Services stopped (data preserved)"

clean:
	@echo "WARNING: This will delete all containers and volumes!"
	@read -p "Continue? (y/N) " -n 1 -r; \
	echo; \
	if [[ $$REPLY =~ ^[Yy]$$ ]]; then \
		docker-compose down -v; \
		echo "✓ Cleanup complete"; \
	else \
		echo "Cancelled"; \
	fi

logs:
	@if [ -z "$(SERVICE)" ]; then \
		echo "Viewing logs for all services (Ctrl+C to stop)..."; \
		docker-compose logs -f; \
	else \
		echo "Viewing logs for $(SERVICE)..."; \
		docker-compose logs -f $(SERVICE); \
	fi

ps:
	@echo "Running containers:"
	docker-compose ps

restart:
	@if [ -z "$(SERVICE)" ]; then \
		echo "Service name required. Usage: make restart SERVICE=api"; \
		exit 1; \
	fi
	@echo "Restarting $(SERVICE)..."
	docker-compose restart $(SERVICE)
	@echo "✓ $(SERVICE) restarted"

shell-db:
	@echo "Connecting to PostgreSQL..."
	docker-compose exec db psql -U schemascout -d schemascout

health:
	@echo "Checking health status..."
	docker-compose ps
	@echo ""
	@echo "Service Health Summary:"
	@for service in db api frontend; do \
		if docker-compose exec -T $$service sh -c "exit 0" >/dev/null 2>&1; then \
			echo "  ✓ $$service is running"; \
		else \
			echo "  ✗ $$service is not running"; \
		fi; \
	done

test-api:
	@echo "Testing API connectivity..."
	@if curl -sf http://localhost:8080/health > /dev/null 2>&1; then \
		echo "✓ API is healthy"; \
		curl -s http://localhost:8080/health | jq . || true; \
	else \
		echo "✗ API is not responding"; \
		echo "  Make sure API is running: make dev"; \
		exit 1; \
	fi

check-env:
	@if [ ! -f .env ]; then \
		echo "❌ .env file not found. Run: make setup"; \
		exit 1; \
	fi

.PHONY: check-env
