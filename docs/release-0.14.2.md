GallineroDesk 0.14.2 para Windows x64

Corrige la búsqueda de equipos cuando una laptop usa el Wi-Fi compartido de otra PC. GallineroDesk en la PC que comparte la conexión anuncia los equipos que detecta directamente en sus otras conexiones locales. La laptop puede seleccionarlos en Inicio o encontrarlos por su código, aunque el punto de acceso use una subred diferente.

Actualiza la laptop y la PC que comparte la conexión a 0.14.2 o posterior. Esta última debe mantener GallineroDesk activo; puede estar en la bandeja. Los destinos que ya responden al descubrimiento local no necesitan cambiar su identidad ni su contraseña.

El descubrimiento añade consultas a las puertas de enlace locales, una caché de diez segundos y anuncios de un solo salto entre direcciones privadas. No hace barridos de rangos IP ni reenvía sesiones. Conserva la comprobación TLS del destino, la contraseña o aceptación y la detección de códigos duplicados. Las direcciones privadas previamente guardadas y autenticadas también permiten reconectar sin exigir la misma subred.

Las tarjetas indican Red compartida y el diagnóstico explica este funcionamiento. Una respuesta al descubrimiento no garantiza una ruta de conexión: el firewall, el aislamiento o el NAT todavía pueden bloquear ciertos sentidos. En el caso laptop hacia PC institucional se comprobó previamente que TCP 49152 es accesible; la prueba final desde la laptop requiere actualizarla.

Validación: pruebas de descubrimiento directo y de un salto, compatibilidad con consultas anteriores, caché y concurrencia, rechazo de destinos públicos o anuncios inválidos, conflictos de identidad, TLS y autorización. No se habilita acceso por Internet ni se modifican el router o las reglas del firewall.
