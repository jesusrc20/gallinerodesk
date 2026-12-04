GallineroDesk 0.13.0 para Windows x64 · Red local

- Descubre automáticamente las PCs disponibles en la misma subred. Inicio y Equipos y sesiones muestran tarjetas con nombre, estado, sesiones y favoritos. Actualización cada 15 segundos y botón para buscar al instante; caducidad de presencia a los 45 segundos.
- Conecta seleccionando una tarjeta y escribiendo su contraseña, sin conocer el código ni copiar identidades. También permite solicitar autorización al usuario y buscar por código.
- Autenticación mutua OPAQUE vinculada al canal TLS: la contraseña verifica también al anfitrión y recupera automáticamente identidades antiguas guardadas. Conserva la contraseña existente, sin 2FA. Una contraseña incorrecta no concede acceso ni altera la confianza.
- Detecta anuncios con un mismo código e identidades diferentes. El descubrimiento no concede acceso ni descarga pantallas.
- Conserva chat, archivos, varias conexiones, permisos, bandeja y actualizaciones públicas sin GitHub.

Actualiza ambas PCs a esta versión desde Ajustes y seguridad > Actualizaciones. Para nuevas instalaciones usa el MSI o el kit. No copies carpetas de configuración entre equipos. La búsqueda necesita la misma subred y comunicación permitida en la red privada de Windows; no atraviesa VLAN ni aislamiento Wi-Fi. El transporte por Internet continúa desactivado.

Verificación: pruebas locales de descubrimiento UDP de varios equipos desconocidos, códigos duplicados, PAKE, identidad antigua, contraseña incorrecta, acceso desactivado, rechazo de relay que termina TLS, permisos, conexiones concurrentes, chat, archivos, vídeo y renderizado WPF. Estas pruebas no sustituyen una comprobación física en dos PCs de tu red.
