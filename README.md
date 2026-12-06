# GallineroDesk para Windows

Asistencia por código de nueve dígitos en la misma red local. Código fuente público; [instaladores y actualizaciones públicos](https://github.com/jesusrc20/gallinerodesk-updates/releases/latest), sin cuentas de GitHub para los usuarios. Internet como transporte de sesiones permanece desactivado.

## Instalar y conectar

Desde 0.15.4, Inicio usa una barra de nueva conexión, una tarjeta del código propio con copia directa y filtros Todos/Favoritos/Recientes/Descubiertos con búsqueda por nombre, código o grupo. Se conservan las conexiones y sus pestañas. El buscador agrupa cambios durante 200 ms y las miniaturas cifradas se reutilizan en una caché acotada de 32 entradas durante 20 segundos, invalidada al guardar o borrar una vista previa. El estado de red sigue disponible en su panel desplegable. El XAML aplicado está en `src/ReaRemote/HomeDashboard.xaml`; `Diseno-Principal-Referencia-AnyDesk.xaml` es una maqueta independiente, no el diseño interno de AnyDesk.

Instala el MSI con el usuario de Windows que utilizará el programa y abre GallineroDesk en ambas PCs. No requiere instalar .NET, Git ni GitHub CLI.

1. La PC que recibe conexiones muestra su código y «Disponible en esta red».
2. En la otra PC, selecciona su nombre en **Equipos disponibles en tu red**. También puedes escribir su código y pulsar Conectar.
3. La persona remota acepta, o introduces la contraseña que ella definió en Ajustes y seguridad → Acceso desatendido. No existe una contraseña predeterminada.

La contraseña requiere al menos diez caracteres. No se requiere 2FA; las configuraciones anteriores se migran a contraseña sola conservando su contraseña. Con contraseña válida no se solicita aceptación. El perfil de permisos del anfitrión limita la sesión: se usa el predeterminado o el perfil específico de la identidad autenticada del controlador. La lista opcional de equipos autorizados añade comprobación de su identidad TLS.

Desde 0.13, la lista descubre PCs desconocidas sin escribir códigos, se renueva cada 15 segundos mientras la ventana está visible y permite actualizar al instante. Muestra nombre, disponibilidad y sesiones anunciadas. Los equipos que dejan de responder caducan a los 45 segundos; no implica que estén encendidos fuera de la LAN. El descubrimiento no autoriza acceso, no captura pantallas ni guarda contactos hasta conectar o marcar un favorito. Ambas PCs deben actualizarse para aparecer automáticamente. Dos identidades con el mismo código se señalan como conflicto.

Desde 0.14, Inicio es una pestaña permanente y cada conexión ocupa una pestaña independiente dentro de una sola ventana. La contraseña y los errores de conexión se muestran en esa pestaña. Al cambiar de pestaña se liberan las teclas y se pausa el vídeo oculto; el chat, los archivos y la conexión siguen activos. Cerrar una pestaña no desconecta otras PCs. Libreta, Permisos, Chat y Acciones están en la barra superior, sin sidebar. Las acciones abren su propio diálogo; la guía se oculta hasta la primera versión estable.

La aplicación instalada se inicia al iniciar sesión en Windows y permanece en la bandeja al cerrar su ventana. Desde allí recibe conexiones y muestra avisos independientes. «Salir de GallineroDesk» termina el proceso. Se puede desactivar el inicio o la permanencia en la bandeja. Esto funciona después del inicio de sesión; no proporciona acceso a credenciales de Windows ni UAC.

## Sesiones y archivos

- Hasta ocho participantes entrantes por defecto; permisos, archivos y desconexión independientes. Captura de vídeo y audio compartida por perfil.
- Pestañas de control, miniaturas de sesiones activas, equipos guardados, grupos, búsqueda y acciones para equipos seleccionados.
- Punteros etiquetados con el nombre de cada usuario, chat compartido, panel flotante y alertas a la derecha.
- Ventana independiente de solicitud con perfiles de permisos, Aceptar/Rechazar y pestañas de actividad, chat y archivos. Las conexiones con contraseña se autorizan directamente y muestran un aviso de conexión activa.
- Tarjetas de favoritos y conexiones recientes en Inicio y Equipos y sesiones, estrella persistente, menú, fecha, código y disponibilidad comprobada en la LAN. Las vistas previas se guardan solo después de una conexión autorizada, cifradas con DPAPI del usuario; pueden borrarse desde el menú de la tarjeta.
- Explorador de archivos con dos paneles, filtro, navegación, envío/recepción, arrastre entre paneles y Ctrl+C/Ctrl+V dentro del explorador de GallineroDesk.
- Recepción automática en sesiones con permiso de archivos. El controlador puede elegir el destino remoto sin pedir aprobación por cada archivo. El acceso usa los permisos del usuario de Windows que ejecuta el anfitrión.
- Carpetas comprimidas, SHA-256, confirmación de guardado, progreso y cancelación. No sobrescribe archivos existentes. Máximo 4 GiB y 100.000 elementos por carpeta; excluye enlaces/junctions y rechaza rutas ZIP inseguras.
- Monitores, audio, portapapeles de texto, grabación MJPEG AVI sin mezcla de audio, F11/Esc, reinicio y reconexión.
- Wake-on-LAN desde las tarjetas y la libreta, con datos de encendido aprendidos automáticamente por descubrimiento o conexión. El usuario no introduce MAC, IP ni puertos. El equipo debe haber sido detectado encendido una vez. Requiere BIOS/UEFI, adaptador, alimentación y red compatibles; no garantiza encender cualquier PC ni puede descubrir una PC apagada desconocida.
- Bloqueo de Windows al desconectarse el último controlador, opcional y desactivado inicialmente. Exportación de diagnóstico sin contraseñas, claves privadas ni pantallas.

## Vídeo

La versión local 0.15.3 incorpora el panel **Pantalla y rendimiento**, inspirado en la referencia visual compartida: perfiles Eficiencia/Equilibrado/Fluido, selección de monitor, vista Original/Reducido/Ajustado, pantalla completa, calidad, cursor local y audio. Los ajustes avanzados conservan códec, FPS, resolución transmitida y bitrate. Los cambios se envían al aplicar; la vista Original puede recortarse si supera el espacio disponible. No cambia la resolución física del equipo remoto. El panel se reutiliza por sesión y sus estadísticas se actualizan una vez por segundo.

JPEG adaptativo funciona sin descargas adicionales. La instalación prepara en segundo plano un motor FFmpeg LGPL descargado directamente de su proveedor, con SHA-256 del paquete y de cada componente fijados en `Assets/video-runtime.json`. Descarga inicial aproximada: 79 MB por PC. Conserva el paquete original con sus licencias y documentación en `%LOCALAPPDATA%\GallineroDesk\video`. Los binarios de ese proveedor no se redistribuyen dentro del instalador de GallineroDesk.

H.264, H.265 y AV1 utilizan codificadores disponibles en la GPU; si no están disponibles se conserva una alternativa compatible. El modo automático prefiere H.265/H.264. Calidad de vídeo permite elegir códec, FPS objetivo, límite de resolución y bitrate, y preparar/verificar el motor. La barra diferencia FPS decodificados y mostrados, objetivo, caudal recibido y RTT. El objetivo no garantiza el rendimiento del equipo o de la red. Las sesiones ocultas pausan vídeo; las capturas y buffers se comparten y reutilizan.

## Red, identidad y actualizaciones

El descubrimiento utiliza UDP 49151; la sesión TCP prefiere 49152 y elige otro puerto libre si es necesario. Desde 0.15.0, las conexiones por código eligen acceso directo o un puente local automáticamente. Una PC con GallineroDesk que alcanza a ambos extremos puede transportar una sesión hacia una laptop detrás de Wi-Fi compartido. Actualiza los clientes y las PCs de enlace a 0.15.0 o posterior y mantén la PC intermedia activa, incluso en la bandeja. No se configuran IP, puertos ni MAC. Las tarjetas indican «Red compartida» y comprueban la ruta disponible, incluido el puente.

La sesión mantiene TLS extremo a extremo dentro del transporte del puente: la contraseña o aceptación, los permisos, el vídeo, el chat y los archivos corresponden al destino. El puente no termina ese TLS ni puede descifrar sus datos. Solo acepta códigos e identidades detectados directamente en una subred privada, sin permitir IP/puertos arbitrarios, bucles ni puentes encadenados. Se conservan hasta cuatro rutas alternativas; las sesiones activas impiden actualizar la PC intermedia. La reconexión vuelve a resolver el código y conserva el enlace si hace falta.

El listado combina UDP, puertas de enlace, contactos locales conocidos y un máximo de dos directorios de PCs detectadas por ronda. La búsqueda por código también puede pedir ayuda a una PC con un solo adaptador. El directorio usa diez segundos de caché y consultas internas de un salto, sin explorar rangos IP. Los errores ICMP no detienen UDP y el receptor puede recuperarse automáticamente. Consultar el directorio o comprobar una ruta no abre una sesión ni guarda confianza. Debe existir un camino permitido: directo o mediante una PC que alcance ambos equipos. El aislamiento completo, un firewall que bloquee todos los caminos o un enlace apagado requieren resolver esa condición de red. No se abren puertos del router ni se habilita transporte por Internet.

El panel de disponibilidad diferencia acceso pausado, ausencia de red, disponibilidad local y recepción comprobada desde otra PC. Las comprobaciones TLS de red no conceden permisos, no guardan confianza y no capturan pantalla. Una recepción externa reciente o una sesión entrante permite mostrar «Activo · recepción comprobada»; escuchar en un puerto por sí solo no garantiza acceso desde cualquier equipo. Revisar red muestra adaptadores, puertos, perfil de Windows y reglas detectadas. Permite configurar, con autorización de administrador de Windows, dos reglas idempotentes limitadas al ejecutable, la subred local y los perfiles privado/dominio. No desactiva el firewall ni cambia el perfil de red. Si el descubrimiento UDP falla pero existe una última dirección privada o de la misma subred y una identidad guardada, se permite intentar esa dirección manteniendo la autenticación y el código.

Permisos permite configurar un perfil general y uno por PC registrada. Las excepciones se vinculan a la huella TLS real del controlador después de una conexión autorizada; un nombre o código anunciado no basta para heredar un perfil. La libreta muestra las PCs pendientes de esa primera conexión. Los cambios se aplican a nuevas sesiones; hay que reconectar las activas.

La identidad del anfitrión reside en `%PROGRAMDATA%\GallineroDesk\device-identity.json`; preferencias, contactos e identidad del controlador están en `%LOCALAPPDATA%\GallineroDesk`. No copies identidades entre PCs. Las contraseñas recordadas, la clave del controlador y el registro privado de autenticación PAKE se protegen con DPAPI del usuario actual. El emparejamiento opcional de controladores no sustituye contraseña o consentimiento.

El acceso por contraseña de 0.13 usa OPAQUE (PAKE mutuo), mediante [Vaultic.OPAQUE.Net 1.4.0](https://github.com/Vaultic-LLC/OPAQUE.Net). El host inscribe localmente su verificador PBKDF2 existente, sin recuperar la contraseña original ni pedir configurarla otra vez. El cliente deriva ese valor con sal e iteraciones acotadas y ejecuta OPAQUE; ni contraseña ni verificador se envían por la red. Las confirmaciones HMAC del secreto OPAQUE vinculan código, parámetros, ambos certificados y el canal `tls-unique` de TLS 1.2, con reanudación desactivada en este flujo. Se rechaza un relay que termine TLS incluso si reenvía OPAQUE y copia certificados. Solo después de autenticación mutua y autorización se guarda o renueva la confianza del equipo. Una clave incorrecta, acceso desactivado o falta de soporte no degrada el protocolo a contraseña en texto ni a consentimiento automático. Se limitan tamaño, tiempo, intentos por origen y trabajo costoso simultáneo. Licencia incluida en el EXE, accesible desde Ayuda.

Conecta con contraseña en ambas PCs actualizadas: no necesitas copiar ni verificar identidades manualmente. Sin contraseña puedes solicitar aceptación; si cambió una identidad ya guardada, se solicita la contraseña para comprobarla automáticamente. Los clientes antiguos conservan su flujo TLS previo, pero necesitan actualizarse para usar PAKE y la lista automática. Un anuncio UDP es información de presencia, no una identidad autenticada. No se afirma conformidad con el RFC OPAQUE final ni una auditoría independiente de esta integración. No borres todas las identidades ni reinstales para resolver un registro antiguo.

Las instalaciones comprueban el canal público al abrir y cada seis horas. Verifican SHA-256 y versión del EXE, aplazan el reemplazo mientras hay sesiones/solicitudes/grabación/reconexión, conservan respaldo y reinician el programa. Los clientes no utilizan tokens ni una sesión de GitHub. Ajustes y seguridad permite comprobar o desactivar las actualizaciones. El repositorio fuente es público por indicación del propietario. El canal separado gallinerodesk-updates distribuye documentación y paquetes compilados.

## Desarrollo y publicación

WPF en .NET 10 LTS, NAudio 2.4.0; nombre técnico `ReaRemote` por compatibilidad.

```powershell
dotnet build .\ReaRemote.sln -c Release
dotnet run --project .\tools\ReaRemote.Smoke -c Release -- --local-code
dotnet run --project .\tools\ReaRemote.Smoke -c Release -- --network-workspace
dotnet run --project .\tools\ReaRemote.Smoke -c Release -- --password-auth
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
