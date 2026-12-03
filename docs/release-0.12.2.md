GallineroDesk 0.12.2 para Windows x64.

Corrige el bloqueo de conexión causado por diferencias entre la identidad anunciada en la red y la guardada en el cliente:

- Si el certificado TLS real coincide con el guardado, un anuncio antiguo ya no bloquea la conexión.
- Se normalizan las huellas guardadas con minúsculas o separadores.
- Si cambió el certificado real, se mantiene el bloqueo y aparece una ventana para verificar únicamente ese equipo. No se borra toda la confianza ni se aceptan certificados distintos automáticamente.
- En la PC de destino: Inicio > Detalles de identidad > Copiar identificación. Pega esa identificación en la ventana de verificación del cliente y pulsa Actualizar identidad y reintentar.
- Guardado de identidades atómico y coordinado entre procesos.

Actualiza también las PCs desde las que intentas conectar. Las contraseñas, favoritos, código y certificado propios se conservan. El acceso habitual continúa usando solo código y contraseña, sin 2FA. No hace falta desinstalar ni borrar carpetas de configuración.

Se mantienen las funciones de 0.12.1 y sus límites: Windows x64 en la misma subred, sin transporte por Internet ni servicio antes de iniciar sesión/UAC.
