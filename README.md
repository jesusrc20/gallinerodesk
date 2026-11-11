# GallineroDesk

Aplicación de asistencia remota para Windows con conexión directa o relay de Internet. Es una implementación propia basada en requisitos observables; no reutiliza código ni el protocolo de AnyDesk.

## Funciones

- Interfaz v0.10 con navegación lateral, logotipo propio, guía integrada y un espacio GallineroDesk Pro inspirado en herramientas editoriales como Notion.
- Demostración sin otra PC: escritorio sintético con ventanas movibles, Notas, Archivos, Actividad, dos monitores, chat y transferencias simuladas.
- Pantalla completa real con F11/Escape y controles de ratón ajustados a cualquier escala DPI.
- Perfiles Ahorro de datos, Equilibrado y Respuesta rápida, con FPS, resolución y calidad adaptados a la latencia medida.
- Una misma aplicación actúa como anfitrión o visor.
- Pantalla remota, teclado y ratón con consentimiento visible.
- Audio del sistema mediante WASAPI loopback.
- Selección entre todos los monitores o una pantalla concreta durante la sesión.
- Vídeo JPEG adaptativo (calidad y frecuencia se ajustan según el coste de captura y el tamaño de cada fotograma).
- Sincronización opcional de texto del portapapeles y chat bidireccional.
- Grabación local del vídeo remoto en un archivo MJPEG AVI.
- Transferencia bidireccional de archivos con aceptación individual, destino elegido por el receptor y verificación SHA-256.
- Código único persistente de nueve dígitos e identidad TLS propia para cada equipo.
- Verificación automática TOFU: la primera conexión guarda la huella y las siguientes bloquean cualquier cambio de identidad.
- Cuentas con contraseñas PBKDF2-SHA256, 2FA TOTP opcional y tokens revocables de 12 horas.
- Relay WebSocket desplegable; la sesión mantiene TLS de extremo a extremo sobre el relay.
- Libreta local de equipos con alias, favoritos y rutas local/relay.
- Permisos granulares por sesión para pantalla, control, audio, portapapeles, archivos, chat y reinicio.
- Invitaciones aleatorias de un solo uso con caducidad configurable.
- Acceso desatendido protegido por contraseña PBKDF2-SHA256 y código TOTP; el secreto TOTP se cifra con la identidad RSA del equipo.
- Reinicio remoto opcional con invitación interna de reconexión válida durante diez minutos.
- Transferencia de carpetas y arrastrar/soltar, con compresión ZIP, verificación SHA-256 y protección contra rutas maliciosas.
- Historial local de conexiones y actualizaciones automáticas desde GitHub Releases, con verificación SHA-256, reemplazo atómico y respaldo de la versión anterior.
- Sin servicio oculto: el acceso desatendido y el inicio con Windows solo se activan expresamente desde la interfaz y pueden revocarse allí mismo.

## Iniciar la aplicación

### Instalar en otra PC

El kit `GallineroDesk-Otra-PC-0.10.0-x64.zip` de GitHub Releases incluye un instalador MSI normal, GitHub CLI oficial, una guía y dos asistentes. Extrae todo el ZIP, ejecuta `1-Instalar-GallineroDesk.msi` y después `2-Configurar-actualizaciones.cmd`. Inicia sesión personalmente en el navegador con una cuenta con acceso al repositorio privado. La herramienta verifica el acceso y guarda la sesión mediante DPAPI para ese usuario de Windows. `3-Comprobar-equipo.cmd` permite comprobar la instalación y consultar sus IPv4 sin modificarla. No se distribuyen identidades ni credenciales de la PC original.

Para generar el kit después de publicar el portátil normal, ejecuta `tools/build-other-pc-kit.ps1`. El script construye un MSI por usuario con WiX 5 y comprueba el SHA-256 de la distribución oficial de GitHub CLI antes de incluirla. Los asistentes de `installer/other-pc` son compatibles con Windows PowerShell 5.1; la PC de destino no necesita instalar .NET ni Git. El MSI solo instala el ejecutable, sus accesos directos y su registro de instalación; no ejecuta scripts de instalación ni copia datos de otra PC.

```powershell
dotnet run --project .\src\ReaRemote\ReaRemote.csproj
```

### Probar el diseño sin otra PC

El modo de prueba de desarrollo se puede iniciar con `--demo`. La versión normal no muestra accesos ni etiquetas de demostración. Los paquetes de demo anteriores siguen disponibles como prereleases y no se distribuyen por el canal de actualizaciones estables.

Si prefieres instalarla, ejecuta `dist/GallineroDesk-Demo-Setup-x64.exe`. Crea accesos directos y registra **GallineroDesk Demo** para su desinstalación, en una carpeta distinta de la versión normal. Para generar ese instalador después de publicar la demo, usa `powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\build-demo-installer.ps1`.

- Abre **Notas** para escribir (Ctrl+A selecciona todo), mueve las ventanas y prueba la rueda.
- Pulsa **F11** para pantalla completa y **Esc** para volver.
- Cambia entre dos monitores, perfiles de rendimiento y escenarios de red fluida, lenta o inestable.
- Prueba **Enviar archivo de ejemplo**, **Pegar texto de ejemplo**, **Probar chat**, **Solo ver** y **Simular reinicio**.
- La sesión de demostración no captura la pantalla, no abre conexiones de red ni inyecta entradas en Windows. Los archivos y el reinicio son ficticios. Audio y portapapeles real están desactivados. Grabar AVI sí crea un archivo local si eliges guardarlo. Las otras secciones de configuración de la aplicación siguen siendo reales.
- Las cifras de latencia/FPS son sintéticas; esta demo sirve para evaluar interfaz e interacciones, no para medir una conexión real.

Compilar el portátil de demostración:

```powershell
dotnet publish .\src\ReaRemote\ReaRemote.csproj -c Release -r win-x64 --self-contained true -p:DemoBuild=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -o .\dist\GallineroDesk-Demo-x64
```

Verificar la demo y renderizar su interfaz:

```powershell
dotnet run --project .\tools\ReaRemote.Smoke\ReaRemote.Smoke.csproj -c Release -- --demo
.\src\ReaRemote\bin\Release\net8.0-windows\GallineroDesk.exe --demo-verify .\analysis-demo
```

### Red local

1. En el anfitrión, abre **Mi equipo** y selecciona **Iniciar en red local**.
2. Comunica por un canal confiable la IP, el puerto y el código único de nueve dígitos.
3. En el visor, abre **Conectar**, introduce esos datos y pulsa **Conectar en red local**. La identidad TLS se verifica y recuerda automáticamente.
4. El anfitrión debe aprobar la solicitud.

### Internet mediante relay

Primero ejecuta el servidor durante el desarrollo:

```powershell
dotnet run --project .\src\ReaRemote.Relay\ReaRemote.Relay.csproj --urls http://127.0.0.1:5080
```

En ambos equipos configura la misma URL en **Relay y cuenta**. No es obligatorio crear una cuenta para la conexión básica. El anfitrión pulsa **Iniciar por Internet**; el visor solo introduce el código único del otro equipo y pulsa **Conectar por Internet**.

La pestaña **Guía paso a paso** de GallineroDesk explica dentro de la aplicación el inicio rápido, la conexión local y por Internet, el control remoto, audio, monitores, portapapeles, chat, archivos, grabación, relay, cuentas, 2FA y solución de problemas.

Para tráfico real de Internet, despliega el relay detrás de HTTPS/WSS. Consulta [la guía del relay](./src/ReaRemote.Relay/README.md).

## Compilar y verificar

```powershell
dotnet build .\ReaRemote.sln -c Release
dotnet run --project .\tools\ReaRemote.Smoke\ReaRemote.Smoke.csproj -c Release
```

La prueba local verifica TLS, audio, vídeo adaptativo, monitores, portapapeles, chat, AVI y archivos en ambas direcciones. La prueba del relay requiere que el servidor esté ejecutándose y además verifica alta, login y 2FA TOTP:

```powershell
dotnet run --project .\tools\ReaRemote.RelaySmoke\ReaRemote.RelaySmoke.csproj -c Release -- http://127.0.0.1:5080
```

## Publicar

```powershell
dotnet publish .\src\ReaRemote\ReaRemote.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o .\dist\GallineroDesk
dotnet publish .\src\ReaRemote.Relay\ReaRemote.Relay.csproj -c Release -o .\dist\GallineroDesk.Relay
```

El ejecutable de escritorio publicado de esta forma requiere .NET 8 Desktop Runtime. El servidor necesita ASP.NET Core Runtime 8 o la imagen Docker indicada en su carpeta.

Para crear el paquete portátil autocontenido y después el instalador por usuario:

```powershell
dotnet publish .\src\ReaRemote\ReaRemote.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -o .\dist\GallineroDesk-Portable-x64
powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1
```

El instalador crea accesos directos, registra la desinstalación por usuario e instala en `%LOCALAPPDATA%\Programs\GallineroDesk`. El instalador y el ejecutable todavía no tienen firma Authenticode; firmarlos exige un certificado de firma de código privado.

### Actualizaciones automáticas desde GitHub

La aplicación instalada en `%LOCALAPPDATA%\Programs\GallineroDesk\GallineroDesk.exe` busca versiones estables de `jesusrc20/gallinerodesk` al abrir y cada seis horas. Descarga `GallineroDesk.exe`, verifica el SHA-256 que publica GitHub y comprueba que la versión interna coincide. Espera a que no haya visor conectado, anfitrión iniciado, grabación o reconexión pendiente; entonces reemplaza el ejecutable y vuelve a abrir la aplicación. El reemplazo es atómico y conserva `GallineroDesk.exe.previous` como respaldo. No altera identidad, preferencias ni accesos directos.

El repositorio es privado. En cada PC se necesita una sesión de GitHub con acceso al repositorio, autenticada mediante Git Credential Manager o GitHub CLI. La aplicación importa esa sesión sin abrir ventanas de autenticación y la protege mediante DPAPI para el usuario actual de Windows en `%LOCALAPPDATA%\GallineroDesk\github-updates.bin`. No se incluyen tokens en el código, los ejecutables ni las publicaciones. Si cambia la sesión, usa **GallineroDesk Pro → Actualizaciones automáticas → Reconectar GitHub**. No copies ese archivo entre PCs.

La casilla **Mantener GallineroDesk actualizado automáticamente** permite desactivarlo. Los fallos de red no impiden usar la aplicación y se reintentan a los quince minutos. Los portátiles y las ejecuciones desde el código solo comprueban versiones mediante el botón manual. Como alternativa avanzada sigue admitiéndose un manifiesto HTTPS como [update-manifest.example.json](./update-manifest.example.json); dejar el campo vacío selecciona GitHub.

Para publicar una nueva versión, incrementa `Version` en `src/ReaRemote/ReaRemote.csproj`, guarda los cambios en Git y súbelos a `main`. Después ejecuta:

```powershell
.\tools\publish-release.ps1
```

El script compila y prueba el código, publica el EXE autocontenido y SHA256SUMS en un borrador de GitHub Releases y lo activa como versión estable solo después de que GitHub confirme su SHA-256. Reutiliza la sesión de Git de esta PC o `GH_TOKEN`/`GITHUB_TOKEN` en un entorno de publicación. No incluye credenciales en los archivos generados. El registro local de la última aplicación se encuentra en `%LOCALAPPDATA%\GallineroDesk\updates\last-result.json`.

## Seguridad y límites

- HTTP/WS solo se acepta para loopback; cualquier relay remoto debe usar HTTPS/WSS.
- El código permanece estable para el equipo y sus usuarios. La identidad y el certificado se guardan en `%PROGRAMDATA%\GallineroDesk\device-identity.json`; una instalación anterior migra automáticamente la identidad de `%PROGRAMDATA%\REA Remote` para conservar el mismo código. Copiar solamente el ejecutable a otra PC genera otro código.
- La primera conexión a un código adopta su huella TLS. Si esa huella cambia después, la conexión se bloquea para advertir una posible suplantación.
- El relay empareja anfitrión y visor por el código único y solo reenvía el flujo TLS cifrado. Las cuentas son opcionales. El servidor puede observar códigos, cuentas cuando se usan, horarios y volumen de tráfico, pero no la pantalla, audio, entradas ni archivos.
- Las contraseñas nunca se guardan en claro. Las cuentas sí necesitan almacenamiento persistente del archivo `data/accounts.json` del servidor.
- Los tokens viven en memoria, caducan a las 12 horas y se revocan al cerrar sesión; reiniciar el relay invalida todos los tokens.
- Los archivos se escriben primero como parciales y solo adoptan su nombre final tras verificar longitud y SHA-256. No se sobrescriben archivos existentes.
- El vídeo usa JPEG adaptativo; los perfiles limitan resolución, calidad y FPS según confirmaciones de fotogramas y tiempo de captura/envío. No implementa H.264/AV1 ni aceleración por GPU.
- La grabación AVI contiene vídeo MJPEG; no mezcla el audio remoto en el archivo.
- El relay no está desplegado automáticamente en un proveedor público: necesitas un servidor, dominio y certificado propios.
- El acceso desatendido funciona dentro de la sesión interactiva del usuario. La reconexión tras reinicio comienza cuando Windows vuelve a iniciar sesión y GallineroDesk se abre automáticamente; no controla la pantalla segura/UAC ni funciona antes del inicio de sesión porque no instala un servicio de Windows en sesión 0.
- No hay conexión P2P con STUN/TURN, impresión remota, VPN/túnel TCP genérico, clientes para macOS/Linux/móviles, libreta de direcciones centralizada ni administración empresarial.
- El ejecutable todavía no tiene firma Authenticode. El instalador por usuario está disponible en el proyecto; las actualizaciones automáticas utilizan las versiones estables de GitHub y su SHA-256. El relay público sigue requiriendo infraestructura propia.

## Relación con REA

REA se utilizó como herramienta de análisis para confirmar aspectos externos observables de AnyDesk, incluido el uso de un identificador estable por equipo. No recuperó su protocolo, códecs ni funciones internas. El código persistente, la confianza TOFU, el protocolo de mensajes, las cuentas, TLS, vídeo adaptativo, audio, transferencia de archivos, chat, 2FA y relay de GallineroDesk son decisiones de diseño independientes.
