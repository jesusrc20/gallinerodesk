GallineroDesk 0.14.3 para Windows x64

Corrige la pérdida del descubrimiento después de que un cliente abandona la red o cierra su puerto. En Windows, las respuestas ICMP de UDP podían detener el receptor aunque el puerto siguiera abierto. Ahora los sockets ignoran los errores de puerto inaccesible y continúan tras errores temporales; una consulta fallida tampoco deja el directorio bloqueado en la caché.

Añade búsqueda por TCP/TLS en la puerta de enlace local, además de UDP. Esto permite obtener el listado y resolver códigos desde una laptop conectada al Wi-Fi compartido cuando no llegan las respuestas UDP. El equipo que comparte la conexión anuncia únicamente sus vecinos privados detectados directamente. La conexión con el destino sigue siendo directa y requiere contraseña o aceptación. El directorio no abre sesiones ni cambia las identidades guardadas.

Actualiza la laptop, la PC que comparte Wi-Fi y los destinos a 0.14.3. Mantén GallineroDesk activo en la PC que comparte la conexión; puede estar en la bandeja. El estado de disponibilidad comprueba también que el receptor de descubrimiento siga ejecutándose. No se habilita acceso por Internet ni se cambia el firewall o el router.

Validación: regresión de clientes UDP que cierran su puerto, respuestas ICMP, consultas repetidas, recuperación de caché, resolución por código y listado TCP con UDP sin respuesta, comprobación de certificados, rechazo de destinos públicos y solicitudes inválidas, y conservación de autorización y confianza.
