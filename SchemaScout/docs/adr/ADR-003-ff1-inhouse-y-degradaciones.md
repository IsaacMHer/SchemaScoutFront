# ADR-003 — FF1 in-house, permutación de dominios finitos y fallback HMAC

**Estado:** aceptada (v2: añade DomainPermutation para dominios finitos)

## Contexto
Cero dependencias externas en runtime; FPE no está en la BCL de .NET. Además
(v2, revisión pregunta 3): FPE sobre un `ENUM` de MySQL produce valores fuera
del conjunto permitido y el INSERT en el destino falla — los dominios finitos
necesitan su propio método.

## Decisión
Tres niveles, seleccionados por `ValueDomainDescriptor` al activar la política:
1. **FF1 (NIST SP 800-38G) implementado in-house** sobre AES de la BCL, con los
   vectores de prueba oficiales de NIST en la suite de tests. Aplica cuando
   radix^longitud >= 10^6.
2. **DomainPermutation** para dominios finitos pequeños (miembros de un ENUM,
   catálogos cerrados): permutación con clave del conjunto capturado en
   `type_facets` — el valor enmascarado es siempre un miembro válido del conjunto.
3. **Tokenización determinista HMAC-SHA256** del valor canónico, mapeada al
   alfabeto de salida, para formatos no representables (GUIDs, emails con
   semántica) o como degradación explícita.

## Alternativas descartadas
- **Librería de terceros:** las opciones .NET para FPE son escasas y de
  mantenimiento dudoso; auditar criptografía ajena no es más barato que
  implementar un estándar con vectores de prueba.
- **Solo tokenización HMAC:** pierde la preservación de formato donde sí es viable.
- **FPE para todo, incluidos enums (v1):** produce valores inválidos en el destino.

## Consecuencias
Código criptográfico propio que exige revisión cuidadosa y tests exhaustivos; a
cambio, control total y cero dependencias. HMAC y DomainPermutation no son
reversibles con la clave (FF1 sí) — aceptable: desenmascarar no es caso de uso.
Es el primer código a escribir del proyecto, junto con el CanonicalValueEncoder:
un bug aquí corrompe datos de forma determinista y silenciosa.
