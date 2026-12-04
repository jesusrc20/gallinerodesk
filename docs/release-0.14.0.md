GallineroDesk 0.14.0 para Windows x64 · Espacio de trabajo en pestañas

- Diseño sin sidebar: Inicio fijo, una pestaña independiente por conexión y cierre individual. Las contraseñas y errores aparecen dentro de la pestaña, sin abrir ventanas de conexión encima.
- Barra superior con Libreta, Permisos, Chat y Acciones. Preferencias, contraseña, actualizaciones, historial, invitaciones y diagnóstico abren diálogos individuales. Guía oculta hasta la primera versión estable.
- Vídeo de pestañas ocultas en pausa, liberación de teclas al cambiar y conexiones/chat/archivos independientes. Pantalla completa integrada y barra de herramientas compacta.
- Estado de disponibilidad con distinción entre servicio local y recepción realmente comprobada desde otra PC. Comprobaciones TLS sin abrir sesiones ni compartir pantallas. Diagnóstico de perfil de red, puertos y reglas; configuración opcional y administrativa de reglas para la aplicación en subred local privada/dominio.
- Libreta orientada a LAN, sin pedir IP, puerto o MAC. Encendido con datos Wake-on-LAN aprendidos automáticamente al detectar/conectar un equipo encendido. BIOS/UEFI, adaptador y alimentación deben ser compatibles; no permite localizar una PC apagada desconocida.
- Perfil de permisos predeterminado y excepciones por identidad autenticada de cada PC. Un código o nombre imitado no hereda permisos. Los cambios se aplican al volver a conectar.
- Conserva autenticación por contraseña sin 2FA ni copia de identidades y actualizaciones públicas sin GitHub.

Actualiza ambas PCs para utilizar los nuevos diagnósticos. La conexión sigue limitada a la misma subred; redes de invitados, VLAN o aislamiento Wi-Fi pueden impedirla. El indicador verde confirma una comprobación reciente, no garantiza acceso desde cualquier computadora. La configuración del firewall requiere autorización del administrador en esa PC; no desactiva protecciones ni cambia redes públicas a privadas.

Validación: compilación sin advertencias; pruebas de autenticación, confianza, diagnóstico TLS sin autorización, perfiles por identidad y rechazo de suplantación de código/nombre, caché de encendido y paquetes Wake-on-LAN, descubrimiento UDP, archivos, chat, conexiones simultáneas y vídeo. Verificación WPF con dos sesiones reales en pestañas, volver a Inicio, cierre independiente, pantalla completa, diálogos y renderizado. Las pruebas usan loopback; el encendido físico y la modificación administrativa del firewall requieren comprobarse en los equipos de destino.
