IF DB_ID(N'sales_demo') IS NULL CREATE DATABASE sales_demo;
GO
USE sales_demo;
GO
IF SUSER_ID(N'pipeline_reader') IS NULL
    CREATE LOGIN pipeline_reader WITH PASSWORD = 'LocalReader123!';
GO
IF USER_ID(N'pipeline_reader') IS NULL
    CREATE USER pipeline_reader FOR LOGIN pipeline_reader;
GO
IF OBJECT_ID(N'dbo.demo_orders', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.demo_orders (
        order_id bigint NOT NULL PRIMARY KEY,
        region nvarchar(100) NOT NULL,
        order_total decimal(12, 2) NOT NULL
    );
    INSERT INTO dbo.demo_orders (order_id, region, order_total) VALUES
        (1001, N'North', 1250.50), (1002, N'South', 875.00),
        (1003, N'North', 420.25), (1004, N'West', 2099.99),
        (1005, N'South', 315.75), (1006, N'West', 640.00);
END;
GO
GRANT SELECT ON dbo.demo_orders TO pipeline_reader;
GO
