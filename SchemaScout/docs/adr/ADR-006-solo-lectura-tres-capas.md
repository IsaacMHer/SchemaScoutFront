# ADR-006 — Solo lectura garantizado en tres capas

**Estado:** aceptada (v2: los puertos reciben DataSourceRef, no conexiones)

## Contexto
Restricción dura: jamás escribir en la base del cliente. Un bug aquí destruye la
confianza en el producto entero.

## Decisión
Defensa en profundidad:
1. **En el registro:** `ProbeAsync` verifica que la credencial carece de
   permisos de escritura (consulta de privilegios por motor) y falla la
   verificación si los tiene.
2. **En la sesión:** transacción de solo lectura donde el motor lo soporta
   (`SET TRANSACTION READ ONLY` en PG/MySQL, `ApplicationIntent=ReadOnly` en
   SQL Server).
3. **En el código:** la capa de acceso a la fuente no expone ejecución
   arbitraria — solo consultas parametrizadas de un catálogo interno auditado.
   Además, las capas de fuente y de metadata store no comparten tipos: cruzar
   conexiones es un error de compilación, no de runtime.

v2 (fuga de infraestructura corregida): los puertos de dominio reciben
`DataSourceRef` (id + engine); el adaptador resuelve credenciales vía
`ISecretStore` internamente. Ninguna cadena de conexión cruza un contrato de
dominio.

## Alternativas descartadas
- **Confiar en la configuración del cliente** ("dennos un usuario read-only"):
  primera línea necesaria, pero indemostrable desde dentro del producto.

## Consecuencias
Fricción deliberada en el onboarding: una credencial con permisos de más se
rechaza en vez de aceptarse con advertencia. Es un feature vendible, no un bug.
