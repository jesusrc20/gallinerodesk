GallineroDesk 0.15.0 para Windows x64

Conexión por código con enlaces locales automáticos. GallineroDesk elige una conexión directa cuando es posible y utiliza una PC intermedia de la LAN cuando el destino está detrás de Wi-Fi compartido o no acepta la ruta directa. Se aplica también al diagnóstico de las tarjetas y a la reconexión de sesiones.

Actualiza a 0.15.0 los equipos desde los que conectas y las PCs que enlazan las redes. Conviene actualizar todos los equipos. No hay que configurar direcciones, puertos, MAC, huellas ni un servidor público. El equipo intermedio debe tener GallineroDesk activo y alcanzar directamente al destino; puede permanecer en la bandeja. Las conexiones transportadas impiden aplicar actualizaciones hasta que terminan.

La contraseña o aceptación se verifica en el destino. La sesión mantiene TLS de extremo a extremo dentro del transporte del puente. Este no recibe contraseñas ni descifra pantalla, chat o archivos. Solo enlaza códigos e identidades encontrados directamente en una red privada; la solicitud no permite indicar una IP o puerto arbitrarios. Se comprueban los certificados del puente y del destino, se rechazan destinos públicos, saltos encadenados y bucles, y se limita el número de conexiones y rutas alternativas.

El listado combina UDP, puertas de enlace, contactos locales conocidos y hasta dos directorios de equipos detectados por ronda. La búsqueda por código puede apoyarse en otro equipo alcanzable de la LAN, incluso si tiene un único adaptador. Se conserva una ruta directa y hasta cuatro alternativas sin barrer rangos de IP. La caché es breve y las consultas internas no vuelven a consultar otros directorios.

Se necesita una ruta física permitida: directa o mediante una PC que alcance ambos extremos. Redes totalmente aisladas, un firewall que bloquee todos los caminos o una PC de enlace apagada no se resuelven solo con un código. No se habilita transporte por Internet ni se modifican el firewall o el router.

Validación: acceso directo y cambio automático al puente, alternativas cuando otro enlace no responde, diagnóstico TLS, autorización/contraseña OPAQUE extremo a extremo, dos participantes con imagen, chat y archivo de 2 MB con integridad verificada, desconexión independiente, cancelación, control de identidades y protección de sesiones durante actualizaciones.
