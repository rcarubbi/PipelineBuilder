CREATE ROLE pipeline_reader LOGIN PASSWORD 'local-demo-reader-password';

CREATE TABLE public.demo_orders (
    order_id bigint PRIMARY KEY,
    region text NOT NULL,
    order_total numeric(12, 2) NOT NULL
);

INSERT INTO public.demo_orders (order_id, region, order_total) VALUES
    (1001, 'North', 1250.50),
    (1002, 'South', 875.00),
    (1003, 'North', 420.25),
    (1004, 'West', 2099.99),
    (1005, 'South', 315.75),
    (1006, 'West', 640.00);

GRANT CONNECT ON DATABASE sales_demo TO pipeline_reader;
GRANT USAGE ON SCHEMA public TO pipeline_reader;
GRANT SELECT ON TABLE public.demo_orders TO pipeline_reader;
