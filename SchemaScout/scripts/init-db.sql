-- SchemaScout Database Initialization Script
-- This script is automatically executed when PostgreSQL container starts
-- Place additional initialization scripts in this directory with .sql extension

-- Create extensions if they don't exist
CREATE EXTENSION IF NOT EXISTS "uuid-ossp";
CREATE EXTENSION IF NOT EXISTS "pgcrypto";

-- Enable logging for development (optional)
-- ALTER SYSTEM SET log_statement = 'all';
-- SELECT pg_reload_conf();

-- Create schema version tracking (optional)
CREATE TABLE IF NOT EXISTS schema_version (
    id SERIAL PRIMARY KEY,
    version INT NOT NULL,
    description TEXT,
    installed_on TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    success BOOLEAN DEFAULT TRUE
);

-- Insert initial schema version
INSERT INTO schema_version (version, description)
VALUES (0, 'Database initialized')
ON CONFLICT DO NOTHING;

-- Add your custom initialization here
-- For example, create tables, indexes, or seed data
-- This will only run on first container start

COMMENT ON TABLE schema_version IS 'Tracks database migration versions';
