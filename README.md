# GallineroDesk

Asistencia remota para Windows, con conexión por código único dentro de la red local. La versión 0.11 simplifica la pantalla de inicio, encuentra automáticamente la dirección del equipo y recibe actualizaciones sin iniciar sesión en GitHub. La conexión por Internet queda deshabilitada por ahora.

## Instalar y conectar

Descarga el MSI o el kit de la [versión pública más reciente](https://github.com/jesusrc20/gallinerodesk-updates/releases/latest). El instalador es por usuario y deja la aplicación en `%LOCALAPPDATA%\Programs\GallineroDesk`. No requiere instalar .NET, Git ni GitHub CLI.

1. Abre GallineroDesk en ambas computadoras.
2. La PC remota muestra **Tu código** y **Disponible en esta red**.
3. Escribe ese código en la otra PC y pulsa **Conectar**.
4. La persona de la PC remota acepta la solicitud.

La búsqueda encuentra la IP, el puerto y la huella TLS del equipo. El código propio se rechaza. **Pausar acceso** deja de anunciar y escuchar; **Reanudar acceso** lo activa de nuevo. Cerrar la aplicación cierra los sockets. No se añade automáticamente al inicio de Windows.

Los equipos deben estar en la misma subred con comunicación permitida. El descubrimiento utiliza UDP 49151 y la sesión TCP utiliza preferentemente 49152, con otro puerto disponible si está ocupado. No atraviesa VLAN, redes de invitados ni aislamiento entre clientes. Permite la aplicación en una red privada de confianza si Windows solicita permiso.

## Funciones de la sesión

Pantalla, ratón y teclado con consentimiento; audio, selección de monitores, perfiles adaptativos, portapapeles opcional, chat, archivos y carpetas con aceptación y SHA-256, grabación MJPEG AVI y pantalla completa con F11/Esc. Las herramientas avanzadas mantienen libreta, permisos, invitaciones, acceso desatendido con contraseña y TOTP, historial y reconexión.

El código y certificado persisten en `%PROGRAMDATA%\GallineroDesk\device-identity.json`. Las preferencias y datos del usuario están en `%LOCALAPPDATA%\GallineroDesk`. No copies identidades entre equipos. La confianza se guarda solo después de verificar TLS y recibir una autorización válida; una identidad diferente a la conocida bloquea la conexión.

## Actualizaciones sin cuentas

El código fuente permanece en el repositorio privado `jesusrc20/gallinerodesk`. El repositorio público `jesusrc20/gallinerodesk-updates` distribuye únicamente documentación e instaladores/ejecutables compilados. Su manifiesto público se descarga desde GitHub Releases/CDN; la aplicación no usa tokens, Git Credential Manager ni una sesión de GitHub.

La instalación busca actualizaciones al abrir y cada seis horas; los errores se reintentan a los quince minutos. Comprueba SHA-256 y la versión interna del EXE. Se aplaza mientras hay una sesión, solicitud de conexión, grabación o reconexión. Un anfitrión disponible pero libre puede reservarse y cerrarse para actualizar sin esperar a que el usuario pause manualmente. El reemplazo es atómico, conserva `GallineroDesk.exe.previous` y vuelve a abrir la aplicación.

**GallineroDesk Pro → Actualizaciones automáticas** permite desactivarlas o buscarlas manualmente. El campo avanzado vacío selecciona el canal público. Las URLs del canal privado anterior se migran. Los portátiles y ejecuciones desde el código solo comprueban manualmente. El resultado de aplicación está en `%LOCALAPPDATA%\GallineroDesk\updates\last-result.json`.

## Desarrollo y pruebas

Solución WPF `ReaRemote.sln`, `net8.0-windows`, NAudio 2.4.0. El nombre técnico se conserva por compatibilidad.

```powershell
dotnet build .\ReaRemote.sln -c Release
dotnet run --project .\tools\ReaRemote.Smoke\ReaRemote.Smoke.csproj -c Release -- --local-code
dotnet run --project .\tools\ReaRemote.Smoke\ReaRemote.Smoke.csproj -c Release -- --updates
dotnet run --project .\tools\ReaRemote.Smoke\ReaRemote.Smoke.csproj -c Release -- --demo
.\src\ReaRemote\bin\Release\net8.0-windows\GallineroDesk.exe --local-verify .\analysis-local
```

`--local-code` prueba sockets UDP/TCP reales por loopback, coincidencia de código/nonce, TLS, autorización, JPEG y cierre. No sustituye una prueba en dos computadoras y sus reglas de red. `--updates` verifica el canal anónimo, integridad, versiones, cancelación, respaldo y migración. `--local-verify` comprueba la interfaz, disponibilidad, pausa/reanudación y cierre sin bloquear la UI, y renderiza el árbol visual propio.

El modo de demostración permanece como herramienta de desarrollo con `--demo`; no se muestra en la interfaz normal ni se publica por el canal estable. El relay de `src/ReaRemote.Relay` permanece como código de desarrollo; no se inicia ni se ofrece en la aplicación normal actual.

## Publicar una versión

Incrementa `Version` en `src/ReaRemote/ReaRemote.csproj`, guarda los cambios y súbelos a `main` privado. Ejecuta:

```powershell
.\tools\publish-release.ps1
```

El script compila, prueba, crea el MSI con WiX 5 y un kit mínimo, y publica los binarios verificados en el repositorio público. Nunca sube el árbol fuente al repositorio público. El autor necesita su sesión de GitHub para publicar; los usuarios no la necesitan para instalar ni actualizar.

Para preparar solo el MSI y el kit después de publicar el portátil:

```powershell
.\tools\build-msi.ps1
.\tools\build-other-pc-kit.ps1 -SkipInstallerBuild
```

`-PublishLegacyBridge` en el publicador crea además una versión puente en el repositorio privado para las instalaciones 0.10 que ya tienen acceso a él. Tras actualizar, usan el canal público. Las demás instalaciones anteriores pueden actualizarse una vez con el nuevo MSI.

## Límites

No hay conexión pública por Internet en esta versión, servicio antes de iniciar sesión, control de pantalla segura/UAC, clientes macOS/Linux/móviles ni paridad completa con AnyDesk. El vídeo es JPEG adaptativo; el AVI no mezcla audio. La distribución aún no tiene firma Authenticode propia. REA y AnyDesk no son dependencias de ejecución.
