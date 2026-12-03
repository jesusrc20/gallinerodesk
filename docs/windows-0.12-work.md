# GallineroDesk 0.12 para Windows

Alcance confirmado el 3 de diciembre de 2026: Windows x64 y red local. Internet y otros sistemas quedan fuera. El origen era el commit 6cd6e2ee39bcd48288dab73af2c7c0e3488638db y la instalación 0.11.0.

## Implementado

.NET 10 LTS; hasta ocho participantes entrantes por defecto, con permisos, transporte y desconexión propios; vídeo/audio compartidos; buffers GDI reutilizados y decodificación BGRA con un único fotograma pendiente por ventana. H.264/H.265/AV1 seleccionados por capacidades reales; JPEG como alternativa. FFmpeg se obtiene directamente del proveedor con hashes fijados y su documentación/licencias originales. No se incluyen sus binarios en nuestra distribución.

Contraseña sin confirmación y sin 2FA, migración de configuraciones antiguas a contraseña sola, límite de intentos por IP, identidades TLS de controladores y lista permitida opcional. Contraseñas recordadas cifradas con DPAPI. Archivos/carpetas automáticos dentro de sesiones autorizadas, exploración en dos paneles, filtros, arrastre/Ctrl+C/Ctrl+V internos, destinos, recibo tras SHA-256, nombres sin sobrescritura, límites de tamaño/expansión y cancelación sin romper la sesión.

Ventanas múltiples, miniaturas activas sin decodificar de nuevo, equipos guardados y grupos con búsqueda, acciones por selección y entrada replicada. Liberación de teclas/botones por participante, foco o desconexión. Chat flotante, avisos a la derecha, punteros etiquetados en anfitrión/visores y pantalla completa. Controles vectoriales de minimizar/maximizar/cerrar. Bandeja, inicio al iniciar sesión, activación de la instancia existente y supervisor de cierres anormales con protección contra bucles. Wake-on-LAN, bloqueo al irse el último controlador y diagnóstico sin secretos/pantallas.

## Validación

Compilación .NET 10 sin avisos. Suites de descubrimiento/código/TLS, actualizaciones anónimas, colaboración y vídeo nativo. Verificadas contraseña real PBKDF2 sin TOTP, migración de configuraciones antiguas a contraseña sola, rechazo de identidades no autorizadas, dos participantes, permisos, chat, cursores, archivos/carpetas/descarga, colisiones de nombre, cancelación de archivo grande y desconexión aislada. Vídeo H.264/H.265 por TLS, AV1 con patrón sintético por software para validar transporte, dos observadores y entrada tardía, pausa/reanudación, cambio de calidad y reconexión. La GPU Intel de esta PC admite H.264/H.265; AV1 de hardware no se validó aquí.

Verificación WPF con renderizado de inicio, equipos, preferencias, sesión nativa, pantalla completa con punteros, explorador, chat y calidad de vídeo; detectó y corrigió iconos ausentes, espacio desaprovechado, estadísticas tapadas y reconexión con pantalla vacía. Las pruebas son locales y no equivalen a una validación entre PCs, Wake-on-LAN físico o trabajo sobre UAC.

## Pendiente y exclusiones

No declarar paridad completa con CrossDesk. Faltan servicio seguro antes de iniciar sesión, credenciales/UAC/Ctrl+Alt+Supr, monitor virtual, cortina y pausa de entrada local, resolución física remota, localización, terminal/MCP y portapapeles integrado con el Explorador de Windows. El antivirus bloqueó el borrador PrivacySession.cs y la política de herramientas rechazó su retirada; se dejaron el borrador y su UI fuera de compilación, control de versiones y paquetes. No ejecutar ni desbloquear esos archivos. La función de bloqueo de Windows utiliza únicamente LockWorkStation.

El inicio en bandeja funciona después de iniciar sesión; no es un servicio. No instalar un servicio SYSTEM desde el directorio modificable del usuario. Un servicio futuro requiere binarios protegidos en Program Files, agente por sesión y un canal IPC con ACL, además de instalación administrativa. La distribución sigue sin firma Authenticode propia.
