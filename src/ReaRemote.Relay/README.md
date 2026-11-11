# GallineroDesk Relay

Servidor de cuentas y relay WebSocket. Incluye contraseñas derivadas con PBKDF2, segundo factor TOTP opcional, tokens revocables y limitación de intentos. El contenido de la sesión viaja dentro de TLS de extremo a extremo; el relay solo reenvía tramas binarias.

Cada anfitrión se registra mientras está conectado mediante su código persistente de nueve dígitos y su huella TLS. El visor introduce únicamente el código; el relay entrega la huella anunciada para que el cliente la compare con su almacén local de equipos confiables. La conexión básica no requiere cuenta; los tokens autenticados siguen disponibles para 2FA y futuras funciones administrativas.

## Desarrollo local

```powershell
dotnet run --project .\src\ReaRemote.Relay\ReaRemote.Relay.csproj --urls http://127.0.0.1:5080
```

En la aplicación usa `http://127.0.0.1:5080`. HTTP/WS únicamente se admite desde `localhost` o una dirección loopback.

## Internet

Publica el servidor detrás de HTTPS con soporte de WebSocket y usa la URL `https://relay.example.com`. Monta `data/` en almacenamiento persistente. El proxy debe limitar el tamaño y duración de conexiones según la capacidad disponible.

```powershell
dotnet publish .\src\ReaRemote.Relay\ReaRemote.Relay.csproj -c Release -o .\src\ReaRemote.Relay\publish
docker build -t gallinerodesk-relay .\src\ReaRemote.Relay
```

No publiques el endpoint por HTTP. Los tokens de sesión duran 12 horas y se pierden cuando reinicia el servidor; las contraseñas se almacenan con PBKDF2-SHA256, sal aleatoria y 210.000 iteraciones. La clave TOTP se guarda en el mismo volumen persistente que la cuenta; protege y cifra ese volumen en producción.
