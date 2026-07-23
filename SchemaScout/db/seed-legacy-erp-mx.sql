-- =============================================================================================
-- SchemaScout — harness de calibración: base legacy sintética "estilo ERP mexicano"
-- =============================================================================================
--
-- Qué es esto: una base PostgreSQL de ~40 tablas que imita el desorden real de un ERP legacy
-- mexicano (nombres en español, convenciones de clave mezcladas: cve_, id_, prefijos húngaros
-- n/num, PKs con nombre de dominio en vez de "id"). NINGUNA tabla declara FOREIGN KEY — tal como
-- en el caso de uso real de SchemaScout — pero los datos sí respetan relaciones reales (con ruido
-- controlado: huérfanos, nulos, columnas "trampa" que parecen FK y no lo son).
--
-- El propósito es servir de fixture para calibrar el motor de inferencia de relaciones
-- (docs/inference-engine.md): las 60 relaciones verdaderas quedan registradas explícitamente en
-- harness.ground_truth_relaciones para que un runner externo (tools/SchemaScout.CalibrationHarness)
-- pueda comparar las hipótesis del motor contra la verdad conocida y reportar precisión/recall/F1.
--
-- Uso:
--   createdb schemascout_harness
--   psql -d schemascout_harness -f db/seed-legacy-erp-mx.sql
--
-- Notas de diseño:
--   - erp_legacy: las 40 tablas "de negocio", sin FKs declaradas. El introspector del harness
--     apunta SOLO a este esquema (IncludedSchemas = ['erp_legacy']), así que harness.* nunca
--     contamina el snapshot con columnas que no son del dominio del ERP.
--   - harness: metadatos del propio harness (ground truth), fuera del alcance de la introspección.
--   - Todas las relaciones del ground truth son de una sola columna: el pipeline v1 de inferencia
--     (InferencePipeline) solo genera candidatos sobre columnas simples (ColumnCatalog exige PK/
--     índice único de una sola columna para ser "padre"); claves compuestas y columnas polimórficas
--     quedan documentadas en el diseño (§5.1/§5.2) pero no implementadas aún, así que no se
--     incluyen aquí para no medir un hueco conocido de cobertura como si fuera error de scoring.
--   - ~3% de huérfanos en las FKs "de negocio" (cliente, vendedor, almacén, moneda, banco, ...):
--     modela borrados de catálogo típicos de legacy y calza con el p₁=0.97 asumido en §1.4 del
--     diseño del motor. Las FKs detalle→encabezado se generan limpias (un detalle sin encabezado
--     no tiene sentido de negocio). Varias columnas quedan NULL a propósito (jefe, banco, proveedor
--     principal, pedido de origen de una factura, forma de pago preferida): FKs opcionales legítimas.
--   - Columnas "trampa" (n_estatus, cve_tipo_articulo, cve_tipo_mov): dominios chicos y densos que
--     por azar caen contenidos en catálogos de tamaño parecido. NO están en el ground truth: existen
--     para que el harness también reporte precisión de verdad (falsos positivos que el modelo debe
--     rechazar), no solo recall.
--
-- Reproducibilidad: se fija la semilla de random() al inicio. setseed() es determinista dentro de
-- una misma versión de PostgreSQL con el mismo plan de ejecución, pero no está garantizado bit a
-- bit entre versiones del motor — no lo trates como un fixture con hashes fijos, solo como "mismo
-- perfil estadístico cada vez que corre".
-- =============================================================================================

BEGIN;

SELECT setseed(0.4237);

CREATE EXTENSION IF NOT EXISTS pgcrypto;

DROP SCHEMA IF EXISTS erp_legacy CASCADE;
DROP SCHEMA IF EXISTS harness CASCADE;
CREATE SCHEMA erp_legacy;
CREATE SCHEMA harness;

SET search_path TO erp_legacy, public;

-- =============================================================================================
-- 1. DDL — catálogos sin dependencias
-- =============================================================================================

CREATE TABLE empresas (
    id_empresa   serial PRIMARY KEY,
    razon_social varchar(150) NOT NULL,
    rfc          varchar(13),
    fecha_alta   date NOT NULL DEFAULT CURRENT_DATE
);

CREATE TABLE paises (
    cve_pais varchar(3) PRIMARY KEY,
    nombre   varchar(80) NOT NULL
);

CREATE TABLE monedas (
    cve_moneda varchar(3) PRIMARY KEY,
    nombre     varchar(60) NOT NULL,
    simbolo    varchar(5)
);

CREATE TABLE bancos (
    id_banco  serial PRIMARY KEY,
    nombre    varchar(100) NOT NULL,
    cve_swift varchar(11)
);

CREATE TABLE formas_pago (
    id_forma_pago serial PRIMARY KEY,
    descripcion   varchar(60) NOT NULL
);

CREATE TABLE unidades_medida (
    cve_unidad  varchar(5) PRIMARY KEY,
    descripcion varchar(60) NOT NULL
);

CREATE TABLE categorias_articulo (
    id_categoria serial PRIMARY KEY,
    nombre       varchar(80) NOT NULL
);

CREATE TABLE departamentos (
    id_departamento serial PRIMARY KEY,
    nombre           varchar(80) NOT NULL
);

CREATE TABLE puestos (
    id_puesto   serial PRIMARY KEY,
    nombre      varchar(80) NOT NULL,
    sueldo_base numeric(10,2)
);

CREATE TABLE impuestos (
    id_impuesto serial PRIMARY KEY,
    descripcion varchar(40) NOT NULL,
    tasa        numeric(5,4) NOT NULL
);

CREATE TABLE listas_precio (
    id_lista_precio serial PRIMARY KEY,
    nombre          varchar(60) NOT NULL
);

-- =============================================================================================
-- 2. DDL — entidades maestras (dependen de los catálogos anteriores, sin FK declarada)
-- =============================================================================================

CREATE TABLE sucursales (
    id_sucursal serial PRIMARY KEY,
    id_empresa  integer NOT NULL,      -- FK real #1 -> empresas.id_empresa
    nombre      varchar(100) NOT NULL,
    direccion   varchar(200),
    telefono    varchar(20)
);

CREATE TABLE estados (
    id_estado serial PRIMARY KEY,
    cve_pais  varchar(3) NOT NULL,     -- FK real #2 -> paises.cve_pais
    nombre    varchar(80) NOT NULL
);

CREATE TABLE municipios (
    id_municipio serial PRIMARY KEY,
    id_estado    integer NOT NULL,     -- FK real #3 -> estados.id_estado
    nombre       varchar(100) NOT NULL
);

CREATE TABLE almacenes (
    id_almacen  serial PRIMARY KEY,
    id_sucursal integer NOT NULL,      -- FK real #4 -> sucursales.id_sucursal
    nombre      varchar(80) NOT NULL
);

CREATE TABLE empleados (
    id_empleado      serial PRIMARY KEY,
    id_departamento  integer NOT NULL, -- FK real #5 -> departamentos.id_departamento
    id_puesto        integer NOT NULL, -- FK real #6 -> puestos.id_puesto
    id_empleado_jefe integer,          -- FK real #7 -> empleados.id_empleado (nullable, self)
    nombre           varchar(120) NOT NULL,
    fecha_alta       date NOT NULL DEFAULT CURRENT_DATE,
    activo           boolean NOT NULL DEFAULT true
);

-- Convención húngara "n": columna sin guion bajo, con marcador de clave pegado al nombre.
CREATE TABLE vendedores (
    id_vendedor  serial PRIMARY KEY,
    "nEmpleado"  integer NOT NULL,     -- FK real #8 -> empleados.id_empleado
    zona         varchar(60),
    meta_mensual numeric(12,2)
);

CREATE TABLE clientes (
    id_cliente               serial PRIMARY KEY,
    uuid_cliente              uuid NOT NULL DEFAULT gen_random_uuid(),
    id_municipio              integer NOT NULL, -- FK real #9  -> municipios.id_municipio
    id_forma_pago_preferida   integer,          -- FK real #10 -> formas_pago.id_forma_pago (nullable)
    razon_social              varchar(150) NOT NULL,
    rfc                       varchar(13),
    telefono                  varchar(20),
    email                     varchar(120),
    fecha_alta                date NOT NULL DEFAULT CURRENT_DATE,
    activo                    boolean NOT NULL DEFAULT true,
    CONSTRAINT uq_clientes_uuid UNIQUE (uuid_cliente)
);

CREATE TABLE proveedores (
    id_proveedor    serial PRIMARY KEY,
    cve_moneda_pago varchar(3) NOT NULL,  -- FK real #11 -> monedas.cve_moneda
    razon_social    varchar(150) NOT NULL,
    rfc             varchar(13),
    telefono        varchar(20),
    fecha_alta      date NOT NULL DEFAULT CURRENT_DATE
);

CREATE TABLE articulos (
    id_articulo           serial PRIMARY KEY,
    id_categoria           integer NOT NULL,     -- FK real #12 -> categorias_articulo.id_categoria
    cve_unidad             varchar(5) NOT NULL,  -- FK real #13 -> unidades_medida.cve_unidad
    id_proveedor_principal integer,              -- FK real #14 -> proveedores.id_proveedor (nullable)
    cve_tipo_articulo      varchar(1) NOT NULL DEFAULT 'P',  -- TRAMPA: 'P'roducto / 'S'ervicio, no es FK
    descripcion            varchar(200) NOT NULL,
    precio_lista           numeric(12,2) NOT NULL,
    activo                 boolean NOT NULL DEFAULT true
);

-- =============================================================================================
-- 3. DDL — catálogo de precios y transaccionales
-- =============================================================================================

CREATE TABLE precios_articulo (
    id_precio       serial PRIMARY KEY,
    id_articulo     integer NOT NULL,  -- FK real #15 -> articulos.id_articulo
    id_lista_precio integer NOT NULL,  -- FK real #16 -> listas_precio.id_lista_precio
    precio          numeric(12,2) NOT NULL
);

-- PK con nombre de dominio (folio) en vez de "id": legacy típico para documentos.
CREATE TABLE pedidos (
    folio_pedido serial PRIMARY KEY,
    id_cliente   integer NOT NULL,      -- FK real #17 -> clientes.id_cliente
    id_vendedor  integer NOT NULL,      -- FK real #18 -> vendedores.id_vendedor
    id_sucursal  integer NOT NULL,      -- FK real #19 -> sucursales.id_sucursal
    cve_moneda   varchar(3) NOT NULL,   -- FK real #20 -> monedas.cve_moneda
    n_estatus    smallint NOT NULL DEFAULT 1,  -- TRAMPA: código de estatus 1..6, no es FK
    fecha_pedido date NOT NULL DEFAULT CURRENT_DATE,
    total        numeric(14,2)
);

CREATE TABLE detalle_pedido (
    id_detalle_pedido serial PRIMARY KEY,
    folio_pedido       integer NOT NULL,  -- FK real #21 -> pedidos.folio_pedido
    id_articulo        integer NOT NULL,  -- FK real #22 -> articulos.id_articulo
    cantidad           numeric(10,2) NOT NULL,
    precio_unitario    numeric(12,2) NOT NULL
);

CREATE TABLE cotizaciones (
    id_cotizacion   serial PRIMARY KEY,
    id_cliente      integer NOT NULL,  -- FK real #23 -> clientes.id_cliente
    id_vendedor     integer NOT NULL,  -- FK real #24 -> vendedores.id_vendedor
    fecha_cotizacion date NOT NULL DEFAULT CURRENT_DATE,
    vigencia_dias   smallint DEFAULT 15
);

CREATE TABLE detalle_cotizacion (
    id_detalle_cotizacion serial PRIMARY KEY,
    id_cotizacion          integer NOT NULL,  -- FK real #25 -> cotizaciones.id_cotizacion
    id_articulo            integer NOT NULL,  -- FK real #26 -> articulos.id_articulo
    cantidad               numeric(10,2) NOT NULL,
    precio_unitario        numeric(12,2) NOT NULL
);

CREATE TABLE facturas (
    folio_factura serial PRIMARY KEY,
    id_cliente     integer NOT NULL,     -- FK real #27 -> clientes.id_cliente
    folio_pedido   integer,              -- FK real #28 -> pedidos.folio_pedido (nullable: venta de mostrador)
    id_forma_pago  integer NOT NULL,     -- FK real #29 -> formas_pago.id_forma_pago
    id_empleado    integer NOT NULL,     -- FK real #30 -> empleados.id_empleado (cajero)
    n_estatus      smallint NOT NULL DEFAULT 1,  -- TRAMPA: código de estatus 1..6, no es FK
    fecha_factura  date NOT NULL DEFAULT CURRENT_DATE,
    subtotal       numeric(14,2),
    total          numeric(14,2)
);

CREATE TABLE detalle_factura (
    id_detalle_factura serial PRIMARY KEY,
    folio_factura        integer NOT NULL,  -- FK real #31 -> facturas.folio_factura
    id_articulo           integer NOT NULL,  -- FK real #32 -> articulos.id_articulo
    id_impuesto            integer NOT NULL,  -- FK real #33 -> impuestos.id_impuesto
    cantidad               numeric(10,2) NOT NULL,
    precio_unitario        numeric(12,2) NOT NULL
);

CREATE TABLE notas_credito (
    id_nota_credito serial PRIMARY KEY,
    folio_factura     integer NOT NULL,  -- FK real #34 -> facturas.folio_factura
    motivo            varchar(200),
    fecha_nota        date NOT NULL DEFAULT CURRENT_DATE,
    monto             numeric(14,2)
);

CREATE TABLE detalle_nota_credito (
    id_detalle_nc  serial PRIMARY KEY,
    id_nota_credito integer NOT NULL,  -- FK real #35 -> notas_credito.id_nota_credito
    id_articulo     integer NOT NULL,  -- FK real #36 -> articulos.id_articulo
    cantidad        numeric(10,2) NOT NULL
);

CREATE TABLE devoluciones (
    id_devolucion    serial PRIMARY KEY,
    folio_factura     integer NOT NULL,  -- FK real #37 -> facturas.folio_factura
    motivo            varchar(200),
    fecha_devolucion  date NOT NULL DEFAULT CURRENT_DATE
);

CREATE TABLE remisiones (
    id_remision   serial PRIMARY KEY,
    id_cliente    integer NOT NULL,  -- FK real #38 -> clientes.id_cliente
    id_almacen    integer NOT NULL,  -- FK real #39 -> almacenes.id_almacen
    fecha_remision date NOT NULL DEFAULT CURRENT_DATE
);

CREATE TABLE detalle_remision (
    id_detalle_remision serial PRIMARY KEY,
    id_remision           integer NOT NULL,  -- FK real #40 -> remisiones.id_remision
    id_articulo           integer NOT NULL,  -- FK real #41 -> articulos.id_articulo
    cantidad              numeric(10,2) NOT NULL
);

CREATE TABLE ordenes_compra (
    id_orden_compra serial PRIMARY KEY,
    id_proveedor      integer NOT NULL,  -- FK real #42 -> proveedores.id_proveedor
    id_almacen        integer NOT NULL,  -- FK real #43 -> almacenes.id_almacen
    "numEmpleado"     integer NOT NULL,  -- FK real #44 -> empleados.id_empleado
    n_estatus         smallint NOT NULL DEFAULT 1,  -- TRAMPA: código de estatus 1..6, no es FK
    fecha_orden       date NOT NULL DEFAULT CURRENT_DATE
);

CREATE TABLE detalle_orden_compra (
    id_detalle_oc   serial PRIMARY KEY,
    id_orden_compra  integer NOT NULL,  -- FK real #45 -> ordenes_compra.id_orden_compra
    id_articulo      integer NOT NULL,  -- FK real #46 -> articulos.id_articulo
    cantidad         numeric(10,2) NOT NULL,
    costo_unitario   numeric(12,2) NOT NULL
);

CREATE TABLE movimientos_inventario (
    id_movimiento           serial PRIMARY KEY,
    id_articulo              integer NOT NULL,  -- FK real #47 -> articulos.id_articulo
    id_almacen               integer NOT NULL,  -- FK real #48 -> almacenes.id_almacen
    "nEmpleadoResponsable"   integer,           -- FK real #49 -> empleados.id_empleado (nullable)
    cve_tipo_mov             varchar(1) NOT NULL, -- TRAMPA: 'E'ntrada / 'S'alida, no es FK
    cantidad                 numeric(10,2) NOT NULL,
    fecha_movimiento         timestamp NOT NULL DEFAULT now()
);

CREATE TABLE pagos (
    id_pago     serial PRIMARY KEY,
    id_cliente   integer NOT NULL,  -- FK real #50 -> clientes.id_cliente
    id_forma_pago integer NOT NULL, -- FK real #51 -> formas_pago.id_forma_pago
    id_banco     integer,           -- FK real #52 -> bancos.id_banco (nullable: pago en efectivo)
    monto        numeric(14,2) NOT NULL,
    fecha_pago   date NOT NULL DEFAULT CURRENT_DATE
);

CREATE TABLE aplicaciones_pago (
    id_aplicacion  serial PRIMARY KEY,
    id_pago         integer NOT NULL,  -- FK real #53 -> pagos.id_pago
    folio_factura   integer NOT NULL,  -- FK real #54 -> facturas.folio_factura
    monto_aplicado  numeric(14,2) NOT NULL
);

CREATE TABLE cheques (
    id_cheque      serial PRIMARY KEY,
    id_pago         integer NOT NULL,  -- FK real #55 -> pagos.id_pago
    id_banco        integer NOT NULL,  -- FK real #56 -> bancos.id_banco
    numero_cheque   varchar(20),
    fecha_cheque    date
);

CREATE TABLE comisiones_vendedor (
    id_comision     serial PRIMARY KEY,
    "numVendedor"   integer NOT NULL,  -- FK real #57 -> vendedores.id_vendedor
    folio_factura   integer NOT NULL,  -- FK real #58 -> facturas.folio_factura
    monto_comision  numeric(12,2) NOT NULL
);

CREATE TABLE direcciones_cliente (
    id_direccion  serial PRIMARY KEY,
    uuid_cliente   uuid NOT NULL,     -- FK real #59 -> clientes.uuid_cliente (clave sustituta limpia)
    id_municipio   integer NOT NULL, -- FK real #60 -> municipios.id_municipio
    calle          varchar(150),
    cp             varchar(10)
);

-- =============================================================================================
-- 4. SEED — catálogos sin dependencias
-- =============================================================================================

INSERT INTO empresas (razon_social, rfc)
SELECT 'Grupo Comercial ' || (ARRAY['del Norte','Peninsular','Bajío','Altiplano'])[1 + (i % 4)] || ' S.A. de C.V.',
       'GCX' || lpad(i::text, 9, '0') || 'A1'
FROM generate_series(1, 3) AS i;

INSERT INTO paises (cve_pais, nombre) VALUES
    ('MX', 'México'), ('US', 'Estados Unidos'), ('CA', 'Canadá'), ('ES', 'España'),
    ('FR', 'Francia'), ('DE', 'Alemania'), ('AR', 'Argentina'), ('BR', 'Brasil'), ('CO', 'Colombia');

INSERT INTO monedas (cve_moneda, nombre, simbolo) VALUES
    ('MXN', 'Peso mexicano', '$'), ('USD', 'Dólar americano', '$'), ('EUR', 'Euro', '€'),
    ('CAD', 'Dólar canadiense', '$'), ('GBP', 'Libra esterlina', '£'), ('JPY', 'Yen japonés', '¥');

INSERT INTO bancos (nombre, cve_swift)
SELECT (ARRAY['BBVA México','Banorte','Santander México','Citibanamex','HSBC México','Scotiabank',
              'Banco Azteca','Inbursa','Banregio','Multiva','Afirme','Banco del Bajío',
              'Actinver','Ve por Más'])[i],
       'BNK' || lpad(i::text, 5, '0') || 'MX'
FROM generate_series(1, 14) AS i;

INSERT INTO formas_pago (descripcion) VALUES
    ('Efectivo'), ('Transferencia electrónica'), ('Cheque nominativo'), ('Tarjeta de crédito'),
    ('Tarjeta de débito'), ('Depósito bancario'), ('Vales de despensa'), ('Pago en especie');

INSERT INTO unidades_medida (cve_unidad, descripcion) VALUES
    ('PZA', 'Pieza'), ('KG', 'Kilogramo'), ('LT', 'Litro'), ('MT', 'Metro'), ('CAJA', 'Caja'),
    ('PAQ', 'Paquete'), ('HRA', 'Hora servicio'), ('SERV', 'Servicio'), ('M2', 'Metro cuadrado'),
    ('M3', 'Metro cúbico'), ('TON', 'Tonelada'), ('GAL', 'Galón'), ('ROLLO', 'Rollo'), ('PAR', 'Par');

INSERT INTO categorias_articulo (nombre)
SELECT (ARRAY['Tornillería','Válvulas','Motores eléctricos','Cablería','Sensores','Filtración',
              'Bombeo','Rodamientos','Empaques','Conectores','Ferretería general','Neumática',
              'Hidráulica','Herramienta manual','Herramienta eléctrica','Soldadura',
              'Seguridad industrial','Lubricantes'])[i]
FROM generate_series(1, 18) AS i;

INSERT INTO departamentos (nombre) VALUES
    ('Ventas'), ('Compras'), ('Almacén'), ('Contabilidad'), ('Recursos Humanos'),
    ('Sistemas'), ('Dirección General'), ('Logística'), ('Facturación'), ('Cobranza');

INSERT INTO puestos (nombre, sueldo_base)
SELECT (ARRAY['Vendedor','Ejecutivo de cuenta','Auxiliar contable','Contador','Almacenista',
              'Jefe de almacén','Comprador','Analista de sistemas','Gerente de sucursal',
              'Cajero','Chofer repartidor','Supervisor de ventas','Auxiliar administrativo',
              'Gerente de compras','Gerente de ventas','Director general','Recepcionista',
              'Auxiliar de cobranza','Analista de crédito','Coordinador de logística',
              'Jefe de recursos humanos','Auxiliar de sistemas'])[i],
       (4500 + (i * 850))::numeric(10,2)
FROM generate_series(1, 22) AS i;

INSERT INTO impuestos (descripcion, tasa) VALUES
    ('IVA tasa general', 0.1600), ('IVA tasa fronteriza', 0.0800), ('IVA tasa cero', 0.0000),
    ('IEPS', 0.0800), ('Exento', 0.0000);

INSERT INTO listas_precio (nombre) VALUES
    ('Lista pública'), ('Lista mayoreo'), ('Lista distribuidor'), ('Lista gobierno'), ('Lista especial');

-- =============================================================================================
-- 5. SEED — entidades maestras
-- =============================================================================================

WITH pool AS (SELECT array_agg(id_empresa) AS a FROM empresas)
INSERT INTO sucursales (id_empresa, nombre, direccion, telefono)
SELECT pool.a[1 + floor(random() * array_length(pool.a, 1))::int],
       'Sucursal ' || (ARRAY['Centro','Norte','Sur','Poniente','Industrial','Plaza Mayor','Aeropuerto',
                              'Zona Dorada','Las Torres','Reforma','Del Valle','Satélite','Anzures',
                              'Roma','Polanco'])[1 + ((gs.i - 1) % 15)],
       'Av. Principal ' || (100 + gs.i)::text || ', Col. Centro',
       '55' || lpad((10000000 + gs.i)::text, 8, '0')
FROM generate_series(1, 15) AS gs(i), pool;

WITH pool AS (SELECT array_agg(cve_pais) AS a FROM paises)
INSERT INTO estados (cve_pais, nombre)
SELECT pool.a[1 + floor(random() * array_length(pool.a, 1))::int],
       'Estado ' || gs.i::text
FROM generate_series(1, 32) AS gs(i), pool;

WITH pool AS (SELECT array_agg(id_estado) AS a FROM estados)
INSERT INTO municipios (id_estado, nombre)
SELECT pool.a[1 + floor(random() * array_length(pool.a, 1))::int],
       'Municipio ' || gs.i::text
FROM generate_series(1, 140) AS gs(i), pool;

WITH pool AS (SELECT array_agg(id_sucursal) AS a FROM sucursales)
INSERT INTO almacenes (id_sucursal, nombre)
SELECT pool.a[1 + floor(random() * array_length(pool.a, 1))::int],
       'Almacén ' || (ARRAY['Central','Refacciones','Materia Prima','Producto Terminado','Devoluciones',
                             'Consignación','Tránsito','Norte','Sur','Maquila'])[1 + ((gs.i - 1) % 10)]
       || ' ' || gs.i::text
FROM generate_series(1, 18) AS gs(i), pool;

WITH pool AS (SELECT array_agg(id_departamento) AS dep, array_agg(id_puesto) AS pue FROM departamentos, puestos)
INSERT INTO empleados (id_departamento, id_puesto, nombre, activo)
SELECT pool.dep[1 + floor(random() * array_length(pool.dep, 1))::int],
       pool.pue[1 + floor(random() * array_length(pool.pue, 1))::int],
       (ARRAY['José','María','Juan','Alejandro','Guadalupe','Fernando','Laura','Ricardo','Patricia',
              'Miguel','Sofía','Roberto','Daniela','Francisco','Adriana','Luis','Carmen','Jorge',
              'Alejandra','Manuel'])[1 + (gs.i % 20)]
       || ' ' ||
       (ARRAY['González','Martínez','López','Hernández','García','Pérez','Sánchez','Ramírez','Flores',
              'Torres','Rivera','Gómez','Díaz','Cruz','Morales','Reyes','Jiménez','Ortiz','Gutiérrez',
              'Chávez'])[1 + ((gs.i * 7) % 20)],
       random() > 0.05
FROM generate_series(1, 130) AS gs(i), pool;

-- Organigrama: los primeros 15 empleados son dirección/gerencia (sin jefe); el resto reporta a
-- alguno de ellos. Se resuelve en UPDATE porque id_empleado_jefe referencia la propia tabla.
UPDATE empleados
SET id_empleado_jefe = CASE
    WHEN id_empleado <= 15 THEN NULL
    ELSE 1 + floor(random() * 15)::int
END;

WITH pool AS (SELECT array_agg(id_empleado) AS a FROM empleados WHERE id_empleado > 15)
INSERT INTO vendedores ("nEmpleado", zona, meta_mensual)
SELECT pool.a[1 + floor(random() * array_length(pool.a, 1))::int],
       (ARRAY['Zona Metropolitana','Zona Norte','Zona Sur','Zona Bajío','Zona Occidente',
              'Zona Sureste','Foráneos'])[1 + (gs.i % 7)],
       (15000 + (gs.i * 500))::numeric(12,2)
FROM generate_series(1, 65) AS gs(i), pool;

WITH pool AS (SELECT array_agg(id_municipio) AS m, array_agg(id_forma_pago) AS fp FROM municipios, formas_pago)
INSERT INTO clientes (id_municipio, id_forma_pago_preferida, razon_social, rfc, telefono, email, activo)
SELECT pool.m[1 + floor(random() * array_length(pool.m, 1))::int],
       CASE WHEN random() < 0.30 THEN NULL
            ELSE pool.fp[1 + floor(random() * array_length(pool.fp, 1))::int] END,
       (ARRAY['Comercializadora','Distribuidora','Grupo','Corporativo','Industrias','Servicios'])[1 + (gs.i % 6)]
       || ' ' ||
       (ARRAY['González','Martínez','López','Hernández','García','Pérez','Sánchez','Ramírez','Flores',
              'Torres','Rivera','Gómez','Díaz','Cruz','Morales','Reyes','Jiménez','Ortiz','Gutiérrez',
              'Chávez'])[1 + ((gs.i * 3) % 20)]
       || ' S.A. de C.V.',
       'COM' || lpad(gs.i::text, 9, '0') || 'B2',
       '55' || lpad((20000000 + gs.i)::text, 8, '0'),
       'contacto' || gs.i::text || '@cliente-legacy.mx',
       random() > 0.04
FROM generate_series(1, 900) AS gs(i), pool;

WITH pool AS (SELECT array_agg(cve_moneda) AS a FROM monedas)
INSERT INTO proveedores (cve_moneda_pago, razon_social, rfc, telefono)
SELECT pool.a[1 + floor(random() * array_length(pool.a, 1))::int],
       'Distribuidora ' ||
       (ARRAY['González','Martínez','López','Hernández','García','Pérez','Sánchez','Ramírez','Flores',
              'Torres','Rivera','Gómez','Díaz','Cruz','Morales'])[1 + (gs.i % 15)]
       || ' S.A. de C.V.',
       'PRV' || lpad(gs.i::text, 9, '0') || 'C3',
       '55' || lpad((30000000 + gs.i)::text, 8, '0')
FROM generate_series(1, 160) AS gs(i), pool;

WITH pool AS (
    SELECT array_agg(id_categoria) AS cat, array_agg(cve_unidad) AS uni, array_agg(id_proveedor) AS prov,
           max(id_proveedor) AS max_prov
    FROM categorias_articulo, unidades_medida, proveedores
)
INSERT INTO articulos (id_categoria, cve_unidad, id_proveedor_principal, cve_tipo_articulo, descripcion, precio_lista, activo)
SELECT pool.cat[1 + floor(random() * array_length(pool.cat, 1))::int],
       pool.uni[1 + floor(random() * array_length(pool.uni, 1))::int],
       CASE WHEN random() < 0.20 THEN NULL
            WHEN random() < 0.02 THEN pool.max_prov + 1 + floor(random() * 5)::int  -- huérfano
            ELSE pool.prov[1 + floor(random() * array_length(pool.prov, 1))::int] END,
       CASE WHEN random() < 0.12 THEN 'S' ELSE 'P' END,
       (ARRAY['Tornillo','Válvula','Motor','Cable','Sensor','Filtro','Bomba','Rodamiento','Empaque',
              'Conector','Broca','Rondana','Tuerca','Manguera','Relevador'])[1 + (gs.i % 15)]
       || ' modelo ' || gs.i::text,
       (50 + (random() * 4500))::numeric(12,2),
       random() > 0.06
FROM generate_series(1, 550) AS gs(i), pool;

-- =============================================================================================
-- 6. SEED — catálogo de precios
-- =============================================================================================

WITH pool AS (SELECT array_agg(id_articulo) AS art, array_agg(id_lista_precio) AS lp FROM articulos, listas_precio)
INSERT INTO precios_articulo (id_articulo, id_lista_precio, precio)
SELECT pool.art[1 + floor(random() * array_length(pool.art, 1))::int],
       pool.lp[1 + floor(random() * array_length(pool.lp, 1))::int],
       (40 + (random() * 4800))::numeric(12,2)
FROM generate_series(1, 550) AS gs(i), pool;

-- =============================================================================================
-- 7. SEED — pedidos, cotizaciones y sus detalles
-- =============================================================================================

WITH pool AS (
    SELECT array_agg(id_cliente) AS cli, max(id_cliente) AS max_cli,
           array_agg(id_vendedor) AS ven,
           array_agg(id_sucursal) AS suc,
           array_agg(cve_moneda) AS mon
    FROM clientes, vendedores, sucursales, monedas
)
INSERT INTO pedidos (id_cliente, id_vendedor, id_sucursal, cve_moneda, n_estatus, total)
SELECT CASE WHEN random() < 0.03 THEN pool.max_cli + 1 + floor(random() * 8)::int  -- huérfano
            ELSE pool.cli[1 + floor(random() * array_length(pool.cli, 1))::int] END,
       pool.ven[1 + floor(random() * array_length(pool.ven, 1))::int],
       pool.suc[1 + floor(random() * array_length(pool.suc, 1))::int],
       pool.mon[1 + floor(random() * array_length(pool.mon, 1))::int],
       1 + floor(random() * 6)::int,
       (500 + (random() * 45000))::numeric(14,2)
FROM generate_series(1, 3200) AS gs(i), pool;

WITH pool AS (SELECT array_agg(folio_pedido) AS ped, array_agg(id_articulo) AS art FROM pedidos, articulos)
INSERT INTO detalle_pedido (folio_pedido, id_articulo, cantidad, precio_unitario)
SELECT pool.ped[1 + floor(random() * array_length(pool.ped, 1))::int],
       pool.art[1 + floor(random() * array_length(pool.art, 1))::int],
       (1 + floor(random() * 40))::numeric(10,2),
       (50 + (random() * 4500))::numeric(12,2)
FROM generate_series(1, 9500) AS gs(i), pool;

WITH pool AS (SELECT array_agg(id_cliente) AS cli, array_agg(id_vendedor) AS ven FROM clientes, vendedores)
INSERT INTO cotizaciones (id_cliente, id_vendedor, vigencia_dias)
SELECT pool.cli[1 + floor(random() * array_length(pool.cli, 1))::int],
       pool.ven[1 + floor(random() * array_length(pool.ven, 1))::int],
       (ARRAY[8, 15, 30, 45])[1 + (gs.i % 4)]
FROM generate_series(1, 1300) AS gs(i), pool;

WITH pool AS (SELECT array_agg(id_cotizacion) AS cot, array_agg(id_articulo) AS art FROM cotizaciones, articulos)
INSERT INTO detalle_cotizacion (id_cotizacion, id_articulo, cantidad, precio_unitario)
SELECT pool.cot[1 + floor(random() * array_length(pool.cot, 1))::int],
       pool.art[1 + floor(random() * array_length(pool.art, 1))::int],
       (1 + floor(random() * 30))::numeric(10,2),
       (50 + (random() * 4500))::numeric(12,2)
FROM generate_series(1, 3800) AS gs(i), pool;

-- =============================================================================================
-- 8. SEED — facturación
-- =============================================================================================

WITH pool AS (
    SELECT array_agg(id_cliente) AS cli,
           array_agg(folio_pedido) AS ped,
           array_agg(id_forma_pago) AS fp,
           array_agg(id_empleado) AS emp
    FROM clientes, pedidos, formas_pago, empleados
)
INSERT INTO facturas (id_cliente, folio_pedido, id_forma_pago, id_empleado, n_estatus, subtotal, total)
SELECT pool.cli[1 + floor(random() * array_length(pool.cli, 1))::int],
       CASE WHEN random() < 0.40 THEN NULL   -- venta de mostrador, sin pedido de origen
            ELSE pool.ped[1 + floor(random() * array_length(pool.ped, 1))::int] END,
       pool.fp[1 + floor(random() * array_length(pool.fp, 1))::int],
       pool.emp[1 + floor(random() * array_length(pool.emp, 1))::int],
       1 + floor(random() * 6)::int,
       (500 + (random() * 40000))::numeric(14,2),
       (580 + (random() * 46000))::numeric(14,2)
FROM generate_series(1, 4200) AS gs(i), pool;

WITH pool AS (
    SELECT array_agg(folio_factura) AS fac, array_agg(id_articulo) AS art, array_agg(id_impuesto) AS imp
    FROM facturas, articulos, impuestos
)
INSERT INTO detalle_factura (folio_factura, id_articulo, id_impuesto, cantidad, precio_unitario)
SELECT pool.fac[1 + floor(random() * array_length(pool.fac, 1))::int],
       pool.art[1 + floor(random() * array_length(pool.art, 1))::int],
       pool.imp[1 + floor(random() * array_length(pool.imp, 1))::int],
       (1 + floor(random() * 25))::numeric(10,2),
       (50 + (random() * 4500))::numeric(12,2)
FROM generate_series(1, 12500) AS gs(i), pool;

WITH pool AS (SELECT array_agg(folio_factura) AS a FROM facturas)
INSERT INTO notas_credito (folio_factura, motivo, monto)
SELECT pool.a[1 + floor(random() * array_length(pool.a, 1))::int],
       (ARRAY['Devolución de mercancía','Descuento posterior a facturación','Error de captura',
              'Bonificación comercial'])[1 + (gs.i % 4)],
       (100 + (random() * 8000))::numeric(14,2)
FROM generate_series(1, 320) AS gs(i), pool;

WITH pool AS (SELECT array_agg(id_nota_credito) AS nc, array_agg(id_articulo) AS art FROM notas_credito, articulos)
INSERT INTO detalle_nota_credito (id_nota_credito, id_articulo, cantidad)
SELECT pool.nc[1 + floor(random() * array_length(pool.nc, 1))::int],
       pool.art[1 + floor(random() * array_length(pool.art, 1))::int],
       (1 + floor(random() * 10))::numeric(10,2)
FROM generate_series(1, 750) AS gs(i), pool;

WITH pool AS (SELECT array_agg(folio_factura) AS a FROM facturas)
INSERT INTO devoluciones (folio_factura, motivo)
SELECT pool.a[1 + floor(random() * array_length(pool.a, 1))::int],
       (ARRAY['Producto defectuoso','Pedido incorrecto','Cliente arrepentido',
              'No cumple especificación'])[1 + (gs.i % 4)]
FROM generate_series(1, 210) AS gs(i), pool;

-- =============================================================================================
-- 9. SEED — remisiones, compras y movimientos de inventario
-- =============================================================================================

WITH pool AS (SELECT array_agg(id_cliente) AS cli, array_agg(id_almacen) AS alm FROM clientes, almacenes)
INSERT INTO remisiones (id_cliente, id_almacen)
SELECT pool.cli[1 + floor(random() * array_length(pool.cli, 1))::int],
       pool.alm[1 + floor(random() * array_length(pool.alm, 1))::int]
FROM generate_series(1, 520) AS gs(i), pool;

WITH pool AS (SELECT array_agg(id_remision) AS rem, array_agg(id_articulo) AS art FROM remisiones, articulos)
INSERT INTO detalle_remision (id_remision, id_articulo, cantidad)
SELECT pool.rem[1 + floor(random() * array_length(pool.rem, 1))::int],
       pool.art[1 + floor(random() * array_length(pool.art, 1))::int],
       (1 + floor(random() * 20))::numeric(10,2)
FROM generate_series(1, 1300) AS gs(i), pool;

WITH pool AS (
    SELECT array_agg(id_proveedor) AS prov, array_agg(id_almacen) AS alm, array_agg(id_empleado) AS emp
    FROM proveedores, almacenes, empleados
)
INSERT INTO ordenes_compra (id_proveedor, id_almacen, "numEmpleado", n_estatus)
SELECT pool.prov[1 + floor(random() * array_length(pool.prov, 1))::int],
       pool.alm[1 + floor(random() * array_length(pool.alm, 1))::int],
       pool.emp[1 + floor(random() * array_length(pool.emp, 1))::int],
       1 + floor(random() * 6)::int
FROM generate_series(1, 850) AS gs(i), pool;

WITH pool AS (SELECT array_agg(id_orden_compra) AS oc, array_agg(id_articulo) AS art FROM ordenes_compra, articulos)
INSERT INTO detalle_orden_compra (id_orden_compra, id_articulo, cantidad, costo_unitario)
SELECT pool.oc[1 + floor(random() * array_length(pool.oc, 1))::int],
       pool.art[1 + floor(random() * array_length(pool.art, 1))::int],
       (1 + floor(random() * 100))::numeric(10,2),
       (30 + (random() * 3000))::numeric(12,2)
FROM generate_series(1, 2500) AS gs(i), pool;

WITH pool AS (
    SELECT array_agg(id_articulo) AS art, array_agg(id_almacen) AS alm, array_agg(id_empleado) AS emp
    FROM articulos, almacenes, empleados
)
INSERT INTO movimientos_inventario (id_articulo, id_almacen, "nEmpleadoResponsable", cve_tipo_mov, cantidad)
SELECT pool.art[1 + floor(random() * array_length(pool.art, 1))::int],
       pool.alm[1 + floor(random() * array_length(pool.alm, 1))::int],
       CASE WHEN random() < 0.50 THEN NULL
            ELSE pool.emp[1 + floor(random() * array_length(pool.emp, 1))::int] END,
       CASE WHEN random() < 0.5 THEN 'E' ELSE 'S' END,
       (1 + floor(random() * 200))::numeric(10,2)
FROM generate_series(1, 6200) AS gs(i), pool;

-- =============================================================================================
-- 10. SEED — pagos, cheques y comisiones
-- =============================================================================================

WITH pool AS (
    SELECT array_agg(id_cliente) AS cli, array_agg(id_forma_pago) AS fp,
           array_agg(id_banco) AS ban, max(id_banco) AS max_ban
    FROM clientes, formas_pago, bancos
)
INSERT INTO pagos (id_cliente, id_forma_pago, id_banco, monto)
SELECT pool.cli[1 + floor(random() * array_length(pool.cli, 1))::int],
       pool.fp[1 + floor(random() * array_length(pool.fp, 1))::int],
       CASE WHEN random() < 0.35 THEN NULL   -- pago en efectivo, sin banco
            WHEN random() < 0.02 THEN pool.max_ban + 1 + floor(random() * 3)::int  -- huérfano
            ELSE pool.ban[1 + floor(random() * array_length(pool.ban, 1))::int] END,
       (200 + (random() * 40000))::numeric(14,2)
FROM generate_series(1, 3600) AS gs(i), pool;

WITH pool AS (SELECT array_agg(id_pago) AS pag, array_agg(folio_factura) AS fac FROM pagos, facturas)
INSERT INTO aplicaciones_pago (id_pago, folio_factura, monto_aplicado)
SELECT pool.pag[1 + floor(random() * array_length(pool.pag, 1))::int],
       pool.fac[1 + floor(random() * array_length(pool.fac, 1))::int],
       (100 + (random() * 30000))::numeric(14,2)
FROM generate_series(1, 4100) AS gs(i), pool;

WITH pool AS (SELECT array_agg(id_pago) AS pag, array_agg(id_banco) AS ban FROM pagos, bancos)
INSERT INTO cheques (id_pago, id_banco, numero_cheque, fecha_cheque)
SELECT pool.pag[1 + floor(random() * array_length(pool.pag, 1))::int],
       pool.ban[1 + floor(random() * array_length(pool.ban, 1))::int],
       lpad((100000 + gs.i)::text, 8, '0'),
       CURRENT_DATE - (floor(random() * 700))::int
FROM generate_series(1, 850) AS gs(i), pool;

WITH pool AS (
    SELECT array_agg(id_vendedor) AS ven, max(id_vendedor) AS max_ven, array_agg(folio_factura) AS fac
    FROM vendedores, facturas
)
INSERT INTO comisiones_vendedor ("numVendedor", folio_factura, monto_comision)
SELECT CASE WHEN random() < 0.02 THEN pool.max_ven + 1 + floor(random() * 4)::int  -- huérfano
            ELSE pool.ven[1 + floor(random() * array_length(pool.ven, 1))::int] END,
       pool.fac[1 + floor(random() * array_length(pool.fac, 1))::int],
       (20 + (random() * 900))::numeric(12,2)
FROM generate_series(1, 2100) AS gs(i), pool;

-- =============================================================================================
-- 11. SEED — direcciones de cliente (caso limpio: clave sustituta UUID)
-- =============================================================================================

WITH pool AS (SELECT array_agg(uuid_cliente) AS uuids, array_agg(id_municipio) AS mun FROM clientes, municipios)
INSERT INTO direcciones_cliente (uuid_cliente, id_municipio, calle, cp)
SELECT CASE WHEN random() < 0.01 THEN gen_random_uuid()  -- huérfano raro: cliente borrado tras la mudanza
            ELSE pool.uuids[1 + floor(random() * array_length(pool.uuids, 1))::int] END,
       pool.mun[1 + floor(random() * array_length(pool.mun, 1))::int],
       'Calle ' || (1 + floor(random() * 999))::int::text || ', Col. ' ||
       (ARRAY['Centro','Del Valle','Las Águilas','San Ángel','Roma Norte','Industrial',
              'Moderna','Jardines'])[1 + (gs.i % 8)],
       lpad((10000 + floor(random() * 89999))::int::text, 5, '0')
FROM generate_series(1, 1050) AS gs(i), pool;

-- =============================================================================================
-- 12. Estadísticas del catálogo (reltuples): la introspección de PostgreSQL lee reltuples y
--     nunca hace COUNT(*) — sin ANALYZE, todas las tablas lucen "sin filas" para el pipeline.
-- =============================================================================================

ANALYZE;

-- =============================================================================================
-- 13. harness.ground_truth_relaciones — las 60 relaciones verdaderas
-- =============================================================================================

CREATE TABLE harness.ground_truth_relaciones (
    id                serial PRIMARY KEY,
    tabla_hija         varchar(60) NOT NULL,
    columna_hija       varchar(60) NOT NULL,
    tabla_padre        varchar(60) NOT NULL,
    columna_padre      varchar(60) NOT NULL,
    es_nullable        boolean NOT NULL,
    tipo_relacion      varchar(40) NOT NULL,
    nota               varchar(200)
);

INSERT INTO harness.ground_truth_relaciones
    (tabla_hija, columna_hija, tabla_padre, columna_padre, es_nullable, tipo_relacion, nota)
VALUES
    ('sucursales', 'id_empresa', 'empresas', 'id_empresa', false, 'simple_int', 'catálogo dense, buen match de nombre'),
    ('estados', 'cve_pais', 'paises', 'cve_pais', false, 'natural_key', 'clave natural varchar'),
    ('municipios', 'id_estado', 'estados', 'id_estado', false, 'simple_int', 'catálogo dense'),
    ('almacenes', 'id_sucursal', 'sucursales', 'id_sucursal', false, 'simple_int', 'catálogo dense'),
    ('empleados', 'id_departamento', 'departamentos', 'id_departamento', false, 'simple_int', 'padre chico y denso'),
    ('empleados', 'id_puesto', 'puestos', 'id_puesto', false, 'simple_int', 'padre chico y denso'),
    ('empleados', 'id_empleado_jefe', 'empleados', 'id_empleado', true, 'self_referencing', 'organigrama, ~11% NULL'),
    ('vendedores', 'nEmpleado', 'empleados', 'id_empleado', false, 'hungarian_prefix', 'convención húngara "n" sin guion bajo'),
    ('clientes', 'id_municipio', 'municipios', 'id_municipio', false, 'simple_int', 'régimen denso'),
    ('clientes', 'id_forma_pago_preferida', 'formas_pago', 'id_forma_pago', true, 'nullable_optional', '~30% NULL'),
    ('proveedores', 'cve_moneda_pago', 'monedas', 'cve_moneda', false, 'natural_key', 'catálogo muy chico (6 valores)'),
    ('articulos', 'id_categoria', 'categorias_articulo', 'id_categoria', false, 'simple_int', 'régimen denso'),
    ('articulos', 'cve_unidad', 'unidades_medida', 'cve_unidad', false, 'natural_key', 'clave natural varchar'),
    ('articulos', 'id_proveedor_principal', 'proveedores', 'id_proveedor', true, 'nullable_optional', '~20% NULL, ~2% huérfanos'),
    ('precios_articulo', 'id_articulo', 'articulos', 'id_articulo', false, 'simple_int', 'régimen denso'),
    ('precios_articulo', 'id_lista_precio', 'listas_precio', 'id_lista_precio', false, 'simple_int', 'catálogo muy chico (5 valores)'),
    ('pedidos', 'id_cliente', 'clientes', 'id_cliente', false, 'simple_int', '~3% huérfanos'),
    ('pedidos', 'id_vendedor', 'vendedores', 'id_vendedor', false, 'simple_int', 'régimen denso'),
    ('pedidos', 'id_sucursal', 'sucursales', 'id_sucursal', false, 'simple_int', 'catálogo chico'),
    ('pedidos', 'cve_moneda', 'monedas', 'cve_moneda', false, 'natural_key', 'catálogo muy chico (6 valores)'),
    ('detalle_pedido', 'folio_pedido', 'pedidos', 'folio_pedido', false, 'detail_to_header', 'PK del padre con nombre de dominio (folio)'),
    ('detalle_pedido', 'id_articulo', 'articulos', 'id_articulo', false, 'simple_int', 'régimen denso'),
    ('cotizaciones', 'id_cliente', 'clientes', 'id_cliente', false, 'simple_int', 'régimen denso'),
    ('cotizaciones', 'id_vendedor', 'vendedores', 'id_vendedor', false, 'simple_int', 'régimen denso'),
    ('detalle_cotizacion', 'id_cotizacion', 'cotizaciones', 'id_cotizacion', false, 'detail_to_header', 'limpia, sin huérfanos'),
    ('detalle_cotizacion', 'id_articulo', 'articulos', 'id_articulo', false, 'simple_int', 'régimen denso'),
    ('facturas', 'id_cliente', 'clientes', 'id_cliente', false, 'simple_int', 'régimen denso'),
    ('facturas', 'folio_pedido', 'pedidos', 'folio_pedido', true, 'nullable_optional', '~40% NULL, venta de mostrador'),
    ('facturas', 'id_forma_pago', 'formas_pago', 'id_forma_pago', false, 'simple_int', 'catálogo chico'),
    ('facturas', 'id_empleado', 'empleados', 'id_empleado', false, 'simple_int', 'régimen denso'),
    ('detalle_factura', 'folio_factura', 'facturas', 'folio_factura', false, 'detail_to_header', 'PK del padre con nombre de dominio (folio)'),
    ('detalle_factura', 'id_articulo', 'articulos', 'id_articulo', false, 'simple_int', 'régimen denso'),
    ('detalle_factura', 'id_impuesto', 'impuestos', 'id_impuesto', false, 'simple_int', 'padre muy chico (5 valores)'),
    ('notas_credito', 'folio_factura', 'facturas', 'folio_factura', false, 'simple_int', 'régimen denso'),
    ('detalle_nota_credito', 'id_nota_credito', 'notas_credito', 'id_nota_credito', false, 'detail_to_header', 'limpia, sin huérfanos'),
    ('detalle_nota_credito', 'id_articulo', 'articulos', 'id_articulo', false, 'simple_int', 'régimen denso'),
    ('devoluciones', 'folio_factura', 'facturas', 'folio_factura', false, 'simple_int', 'régimen denso'),
    ('remisiones', 'id_cliente', 'clientes', 'id_cliente', false, 'simple_int', 'régimen denso'),
    ('remisiones', 'id_almacen', 'almacenes', 'id_almacen', false, 'simple_int', 'catálogo chico'),
    ('detalle_remision', 'id_remision', 'remisiones', 'id_remision', false, 'detail_to_header', 'limpia, sin huérfanos'),
    ('detalle_remision', 'id_articulo', 'articulos', 'id_articulo', false, 'simple_int', 'régimen denso'),
    ('ordenes_compra', 'id_proveedor', 'proveedores', 'id_proveedor', false, 'simple_int', 'régimen denso'),
    ('ordenes_compra', 'id_almacen', 'almacenes', 'id_almacen', false, 'simple_int', 'catálogo chico'),
    ('ordenes_compra', 'numEmpleado', 'empleados', 'id_empleado', false, 'hungarian_prefix', 'convención húngara "num"'),
    ('detalle_orden_compra', 'id_orden_compra', 'ordenes_compra', 'id_orden_compra', false, 'detail_to_header', 'limpia, sin huérfanos'),
    ('detalle_orden_compra', 'id_articulo', 'articulos', 'id_articulo', false, 'simple_int', 'régimen denso'),
    ('movimientos_inventario', 'id_articulo', 'articulos', 'id_articulo', false, 'simple_int', 'régimen denso'),
    ('movimientos_inventario', 'id_almacen', 'almacenes', 'id_almacen', false, 'simple_int', 'catálogo chico'),
    ('movimientos_inventario', 'nEmpleadoResponsable', 'empleados', 'id_empleado', true, 'hungarian_prefix', 'convención húngara "n", ~50% NULL'),
    ('pagos', 'id_cliente', 'clientes', 'id_cliente', false, 'simple_int', 'régimen denso'),
    ('pagos', 'id_forma_pago', 'formas_pago', 'id_forma_pago', false, 'simple_int', 'catálogo chico'),
    ('pagos', 'id_banco', 'bancos', 'id_banco', true, 'nullable_optional', '~35% NULL (efectivo), ~2% huérfanos'),
    ('aplicaciones_pago', 'id_pago', 'pagos', 'id_pago', false, 'detail_to_header', 'limpia, sin huérfanos'),
    ('aplicaciones_pago', 'folio_factura', 'facturas', 'folio_factura', false, 'simple_int', 'régimen denso'),
    ('cheques', 'id_pago', 'pagos', 'id_pago', false, 'simple_int', 'régimen denso'),
    ('cheques', 'id_banco', 'bancos', 'id_banco', false, 'simple_int', 'catálogo chico'),
    ('comisiones_vendedor', 'numVendedor', 'vendedores', 'id_vendedor', false, 'hungarian_prefix', 'convención húngara "num", ~2% huérfanos'),
    ('comisiones_vendedor', 'folio_factura', 'facturas', 'folio_factura', false, 'simple_int', 'régimen denso'),
    ('direcciones_cliente', 'uuid_cliente', 'clientes', 'uuid_cliente', false, 'uuid_surrogate', 'clave sustituta UUID: único candidato razonable a clase Confirmada'),
    ('direcciones_cliente', 'id_municipio', 'municipios', 'id_municipio', false, 'simple_int', 'régimen denso');

DO $$
DECLARE
    total_relaciones integer;
BEGIN
    SELECT count(*) INTO total_relaciones FROM harness.ground_truth_relaciones;
    IF total_relaciones <> 60 THEN
        RAISE EXCEPTION 'Se esperaban exactamente 60 relaciones de ground truth, se insertaron %', total_relaciones;
    END IF;
END $$;

-- Cero FKs declaradas: verificación de la premisa del harness (base "legacy", sin catálogo de FKs).
DO $$
DECLARE
    total_fks integer;
BEGIN
    SELECT count(*) INTO total_fks
    FROM pg_constraint
    WHERE contype = 'f'
      AND connamespace = 'erp_legacy'::regnamespace;
    IF total_fks <> 0 THEN
        RAISE EXCEPTION 'Se esperaban 0 foreign keys declaradas en erp_legacy, se encontraron %', total_fks;
    END IF;
END $$;

COMMIT;

-- =============================================================================================
-- Resumen para quien corre el script a mano.
-- =============================================================================================
DO $$
DECLARE
    n_tablas integer;
BEGIN
    SELECT count(*) INTO n_tablas FROM information_schema.tables WHERE table_schema = 'erp_legacy';
    RAISE NOTICE 'erp_legacy: % tablas sembradas, 0 FKs declaradas, 60 relaciones reales en harness.ground_truth_relaciones.', n_tablas;
END $$;
