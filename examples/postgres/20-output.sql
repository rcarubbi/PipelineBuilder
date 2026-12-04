DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pipeline_writer') THEN
        ALTER ROLE pipeline_writer WITH LOGIN PASSWORD 'local-demo-writer-password';
    ELSE
        CREATE ROLE pipeline_writer WITH LOGIN PASSWORD 'local-demo-writer-password';
    END IF;
END
$$;

CREATE TABLE IF NOT EXISTS public.imported_customers (
    id bigint PRIMARY KEY,
    name text NOT NULL,
    age bigint NOT NULL,
    country text NOT NULL
);

GRANT CONNECT, TEMPORARY ON DATABASE sales_demo TO pipeline_writer;
GRANT USAGE ON SCHEMA public TO pipeline_writer;
GRANT SELECT, INSERT, UPDATE ON TABLE public.imported_customers TO pipeline_writer;
