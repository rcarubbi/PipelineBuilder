WHENEVER SQLERROR EXIT SQL.SQLCODE
ALTER SESSION SET CONTAINER = XEPDB1;
ALTER SESSION SET CURRENT_SCHEMA = pipeline_demo;

CREATE TABLE demo_orders (
    order_id NUMBER(18) PRIMARY KEY,
    region VARCHAR2(100) NOT NULL,
    order_total NUMBER(12, 2) NOT NULL
);

INSERT ALL
    INTO demo_orders VALUES (1001, 'North', 1250.50)
    INTO demo_orders VALUES (1002, 'South', 875.00)
    INTO demo_orders VALUES (1003, 'North', 420.25)
    INTO demo_orders VALUES (1004, 'West', 2099.99)
    INTO demo_orders VALUES (1005, 'South', 315.75)
    INTO demo_orders VALUES (1006, 'West', 640.00)
SELECT 1 FROM dual;
COMMIT;
