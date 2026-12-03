# GallineroDesk para Windows

Asistencia por código de nueve dígitos en la misma red local. Código fuente público; [instaladores y actualizaciones públicos](https://github.com/jesusrc20/gallinerodesk-updates/releases/latest), sin cuentas de GitHub para los usuarios. Internet como transporte de sesiones permanece desactivado.

## Instalar y conectar

Instala el MSI con el usuario de Windows que utilizará el programa y abre GallineroDesk en ambas PCs. No requiere instalar .NET, Git ni GitHub CLI.

1. La PC que recibe conexiones muestra su código y «Disponible en esta red».
2. En la otra PC, escribe ese código y pulsa Conectar.
3. La persona remota acepta, o introduces la contraseña que ella definió en Ajustes y seguridad → Acceso desatendido. No existe una contraseña predeterminada.

La contraseña requiere al menos diez caracteres. No se requiere 2FA; las configuraciones anteriores se migran a contraseña sola conservando su contraseña. Con contraseña válida no se solicita aceptación. Los permisos del anfitrión siempre limitan la sesión. La lista opcional de equipos autorizados añade comprobación de la identidad TLS del controlador.

La aplicación instalada se inicia al iniciar sesión en Windows y permanece en la bandeja al cerrar su ventana. Desde allí recibe conexiones y muestra avisos independientes. «Salir de GallineroDesk» termina el proceso. Se puede desactivar el inicio o la permanencia en la bandeja. Esto funciona después del inicio de sesión; no proporciona acceso a credenciales de Windows ni UAC.

## Sesiones y archivos

- Hasta ocho participantes entrantes por defecto; permisos, archivos y desconexión independientes. Captura de vídeo y audio compartida por perfil.
- Varias ventanas de control, miniaturas de sesiones activas, equipos guardados, grupos, búsqueda y acciones para equipos seleccionados.
- Punteros etiquetados con el nombre de cada usuario, chat compartido, panel flotante y alertas a la derecha.
- Ventana independiente de solicitud con perfiles de permisos, Aceptar/Rechazar y pestañas de actividad, chat y archivos. Las conexiones con contraseña se autorizan directamente y muestran un aviso de conexión activa.
- Tarjetas de favoritos y conexiones recientes en Inicio y Equipos y sesiones, estrella persistente, menú, fecha, código y disponibilidad comprobada en la LAN. Las vistas previas se guardan solo después de una conexión autorizada, cifradas con DPAPI del usuario; pueden borrarse desde el menú de la tarjeta.
- Explorador de archivos con dos paneles, filtro, navegación, envío/recepción, arrastre entre paneles y Ctrl+C/Ctrl+V dentro del explorador de GallineroDesk.
- Recepción automática en sesiones con permiso de archivos. El controlador puede elegir el destino remoto sin pedir aprobación por cada archivo. El acceso usa los permisos del usuario de Windows que ejecuta el anfitrión.
- Carpetas comprimidas, SHA-256, confirmación de guardado, progreso y cancelación. No sobrescribe archivos existentes. Máximo 4 GiB y 100.000 elementos por carpeta; excluye enlaces/junctions y rechaza rutas ZIP inseguras.
- Monitores, audio, portapapeles de texto, grabación MJPEG AVI sin mezcla de audio, F11/Esc, reinicio y reconexión.
- Wake-on-LAN desde la libreta cuando hay MAC conocida. Requiere BIOS/UEFI, adaptador, alimentación y red compatibles; no garantiza encender cualquier PC.
- Bloqueo de Windows al desconectarse el último controlador, opcional y desactivado inicialmente. Exportación de diagnóstico sin contraseñas, claves privadas ni pantallas.

## Vídeo

JPEG adaptativo funciona sin descargas adicionales. La instalación prepara en segundo plano un motor FFmpeg LGPL descargado directamente de su proveedor, con SHA-256 del paquete y de cada componente fijados en `Assets/video-runtime.json`. Descarga inicial aproximada: 79 MB por PC. Conserva el paquete original con sus licencias y documentación en `%LOCALAPPDATA%\GallineroDesk\video`. Los binarios de ese proveedor no se redistribuyen dentro del instalador de GallineroDesk.

H.264, H.265 y AV1 utilizan codificadores disponibles en la GPU; si no están disponibles se conserva una alternativa compatible. El modo automático prefiere H.265/H.264. Calidad de vídeo permite elegir códec, FPS objetivo, límite de resolución y bitrate, y preparar/verificar el motor. La barra diferencia FPS decodificados y mostrados, objetivo, caudal recibido y RTT. El objetivo no garantiza el rendimiento del equipo o de la red. Las sesiones ocultas pausan vídeo; las capturas y buffers se comparten y reutilizan.

## Red, identidad y actualizaciones

El descubrimiento utiliza UDP 49151; la sesión TCP prefiere 49152 y elige otro puerto libre si es necesario. Requiere la misma subred, comunicación permitida y la aplicación autorizada en la red privada de Windows. VLAN, invitados o aislamiento Wi-Fi pueden impedir la búsqueda. No se abren puertos del router ni se activa un relay público.

La identidad del anfitrión reside en `%PROGRAMDATA%\GallineroDesk\device-identity.json`; preferencias, contactos e identidad del controlador están en `%LOCALAPPDATA%\GallineroDesk`. No copies identidades entre PCs. Las contraseñas recordadas y la clave del controlador se protegen con DPAPI del usuario actual. La confianza del anfitrión se guarda tras una autorización válida; un cambio de huella bloquea el acceso. El emparejamiento de controladores no sustituye contraseña o consentimiento.

Desde 0.12.2 se comprueba el certificado real contra la identidad recordada antes de decidir si hubo un cambio. Un anuncio UDP antiguo no invalida un certificado que sí coincide. Si el certificado real cambió, el cliente ofrece verificación por equipo: en la PC de destino abre Inicio → Detalles de identidad → Copiar identificación; pega ese texto en el cliente para actualizar solo ese registro y reintentar. No se envía la contraseña antes de verificar TLS ni se aceptan cambios automáticamente. Esta comprobación excepcional no añade 2FA al acceso habitual. No borres `trusted-devices.json` completo ni reinstales para intentar resolver un registro antiguo.

Las instalaciones comprueban el canal público al abrir y cada seis horas. Verifican SHA-256 y versión del EXE, aplazan el reemplazo mientras hay sesiones/solicitudes/grabación/reconexión, conservan respaldo y reinician el programa. Los clientes no utilizan tokens ni una sesión de GitHub. Ajustes y seguridad permite comprobar o desactivar las actualizaciones. El repositorio fuente es público por indicación del propietario. El canal separado gallinerodesk-updates distribuye documentación y paquetes compilados.

## Desarrollo y publicación

WPF en .NET 10 LTS, NAudio 2.4.0; nombre técnico `ReaRemote` por compatibilidad.

```powershell
dotnet build .\ReaRemote.sln -c Release
dotnet run --project .\tools\ReaRemote.Smoke -c Release -- --local-code
dotnet run --project .\tools\ReaRemote.Smoke -c Release -- --identity-trust
dotnet run --project .\tools\ReaRemote.Smoke -c Release -- --updates
dotnet run --project .\tools\ReaRemote.Smoke -c Release -- --collaboration
dotnet run --project .\tools\ReaRemote.Smoke -c Release -- --install-video
dotnet run --project .\tools\ReaRemote.Smoke -c Release -- --native-video
.\src\ReaRemote\bin\Release\net10.0-windows\GallineroDesk.exe --local-verify .\analysis-local\ui
```

Las pruebas de red usan loopback. Las de vídeo usan un patrón sintético, incluidos dos observadores, incorporación posterior, pausa, reanudación, cambio de códec y reconexión. La verificación WPF renderiza la interfaz propia, explorador, chat, ajustes y vídeo. No sustituyen pruebas físicas entre computadoras ni el encendido real de otro equipo. La demostración permanece exclusivamente como herramienta de desarrollo; no aparece en la interfaz normal.

Después de incrementar la versión, guardar y subir el commit a `main` público, `tools/publish-release.ps1` compila, prueba, crea MSI/kit y publica hashes y manifiesto anónimo. Solo el autor autentica para publicar. El canal separado de actualizaciones recibe paquetes y documentación, sin claves, datos personales ni una copia del árbol fuente.

## Alcance pendiente

La entrega 0.12 cubre la colaboración y las funciones anteriores; no constituye paridad completa con CrossDesk. Faltan servicio antes de iniciar sesión, escritorio seguro/UAC/Ctrl+Alt+Supr, monitor virtual para equipos sin pantalla, cortina y bloqueo de entrada local, cambio de resolución física remota, selector de idiomas, cliente de terminal/MCP y portapapeles de archivos integrado con el Explorador de Windows. Un borrador de privacidad fue bloqueado por la protección de Windows y se excluyó de compilación y distribución. No se desactivó ni eludió esa protección.

Los clientes macOS/Linux/móviles y el transporte por Internet quedan fuera por indicación del usuario. La distribución aún no tiene certificado Authenticode propio.
