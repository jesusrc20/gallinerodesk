using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace ReaRemote;

internal enum DemoNetworkCondition { Fast, Slow, Unstable }
internal sealed record DemoDesktopSnapshot(string Application, string Notes, int Clicks, int Scrolls, int WindowX, int WindowY, string DisplayId, int ReceivedItems);

// An entirely synthetic desktop. This class never captures the screen, injects native
// input, opens a socket or executes a system command.
internal sealed class DemoSession : IAsyncDisposable
{
    public const int Width = 1440;
    public const int Height = 810;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cancellation = new();
    private readonly List<string> _files = ["Bienvenida.txt", "Propuesta de diseño.pdf", "Fotos del proyecto", "Presupuesto.xlsx"];
    private readonly List<string> _events = ["Sesión de demostración iniciada"];
    private Task? _loop;
    private string _application = "Inicio";
    private string _notes = "Escribe aquí para probar el teclado.\nEstas notas solo viven en la demo.";
    private string _displayId = "demo-main";
    private PerformanceMode _mode;
    private DemoNetworkCondition _network;
    private int _clicks;
    private int _scrolls;
    private int _windowX = 275;
    private int _windowY = 125;
    private Point _pointer = new(770, 490);
    private Point? _dragOffset;
    private bool _shift;
    private bool _control;
    private bool _selectAll;
    private bool _windowVisible = true;
    private int _receivedItems;
    private string _toast = "Bienvenido a PC de prueba. Abre una app de la izquierda.";
    private DateTime _toastUntil = DateTime.UtcNow.AddSeconds(8);
    private DateTime _restartUntil;

    public DemoSession(PerformanceMode mode) => _mode = mode;
    public event Action<byte[]>? FrameReceived;
    public event Action<PerformanceTelemetryMessage>? TelemetryReceived;
    public event Action<ChatMessage>? ChatReceived;
    public event Action<string>? StatusChanged;

    public static DisplayListMessage Displays(string selectedId = "demo-main") => new(
        [new("demo-main", "Demo · monitor 1", 0, 0, Width, Height, true, false),
         new("demo-second", "Demo · monitor 2", Width, 0, Width, Height, false, false)], selectedId);

    public DemoDesktopSnapshot Snapshot
    {
        get { lock (_gate) return new(_application, _notes, _clicks, _scrolls, _windowX, _windowY, _displayId, _receivedItems); }
    }

    public void Start() => _loop = Task.Run(RenderLoopAsync);

    public void SetMode(PerformanceMode mode) { lock (_gate) _mode = mode; }
    public void SetNetwork(DemoNetworkCondition condition) { lock (_gate) _network = condition; }
    public void SelectDisplay(string id)
    {
        if (id is not ("demo-main" or "demo-second")) return;
        lock (_gate)
        {
            _displayId = id;
            _application = id == "demo-main" ? "Inicio" : "Actividad";
            _windowVisible = true;
            Toast("Monitor de demostración cambiado");
        }
    }

    public void Apply(PointerCommand command)
    {
        if (!double.IsFinite(command.X) || !double.IsFinite(command.Y)) return;
        lock (_gate)
        {
            _pointer = new((int)(Math.Clamp(command.X, 0, 1) * (Width - 1)), (int)(Math.Clamp(command.Y, 0, 1) * (Height - 1)));
            if (command.Action == PointerAction.Move && _dragOffset is { } offset)
            {
                _windowX = Math.Clamp(_pointer.X - offset.X, 190, Width - 855);
                _windowY = Math.Clamp(_pointer.Y - offset.Y, 90, Height - 550);
            }
            if (command.Action == PointerAction.LeftUp) _dragOffset = null;
            if (command.Action == PointerAction.Wheel)
            {
                _scrolls += Math.Sign(command.WheelDelta);
                Toast($"Rueda recibida · desplazamiento {_scrolls}");
            }
            if (command.Action == PointerAction.RightDown)
            {
                _clicks++;
                Toast($"Clic derecho recibido en {_pointer.X}, {_pointer.Y}");
                Log("Clic derecho del ratón");
            }
            if (command.Action != PointerAction.LeftDown) return;
            _clicks++;

            string[] apps = ["Inicio", "Notas", "Archivos", "Actividad"];
            for (var i = 0; i < apps.Length; i++)
            {
                if (new Rectangle(30, 150 + i * 96, 145, 78).Contains(_pointer))
                {
                    _application = apps[i];
                    _windowVisible = true;
                    _windowX = 275;
                    _windowY = 125;
                    Log($"Abriste {apps[i]}");
                    return;
                }
            }
            if (new Rectangle(25, Height - 53, 250, 43).Contains(_pointer))
            {
                _windowVisible = true;
                _application = "Inicio";
            }
            if (!_windowVisible) return;
            if (new Rectangle(_windowX + 790, _windowY, 50, 48).Contains(_pointer))
            {
                _windowVisible = false;
                Toast("Ventana cerrada. Abre otra app desde la izquierda.");
                return;
            }
            if (new Rectangle(_windowX, _windowY, 790, 48).Contains(_pointer))
            {
                _dragOffset = new Point(_pointer.X - _windowX, _pointer.Y - _windowY);
                return;
            }
            if (_application == "Inicio" && new Rectangle(_windowX + 32, _windowY + 340, 255, 43).Contains(_pointer))
            {
                _application = "Notas";
                Log("Prueba de escritura iniciada");
            }
            if (_application == "Archivos" && new Rectangle(_windowX + 32, _windowY + 340, 255, 43).Contains(_pointer))
            {
                _files.Add($"Documento de prueba {_files.Count - 3}.txt");
                _scrolls = -Math.Max(0, _files.Count - 4);
                Toast("Archivo ficticio creado; no se escribió en tu disco");
                Log("Creaste un archivo de ejemplo");
            }
        }
    }

    public void Apply(KeyCommand command)
    {
        lock (_gate)
        {
            if (command.VirtualKey is 16 or 160 or 161) { _shift = command.IsDown; return; }
            if (command.VirtualKey is 17 or 162 or 163) { _control = command.IsDown; return; }
            if (!command.IsDown || _application != "Notas" || !_windowVisible) return;
            if (_control)
            {
                if (command.VirtualKey == 65) _selectAll = true;
                return;
            }
            if (command.VirtualKey == 8)
            {
                _notes = _selectAll ? string.Empty : _notes.Length > 0 ? _notes[..^1] : string.Empty;
                _selectAll = false;
                return;
            }
            if (command.VirtualKey == 46 && _selectAll) { _notes = string.Empty; _selectAll = false; return; }
            var value = command.VirtualKey switch
            {
                >= 65 and <= 90 => (_shift ? (char)command.VirtualKey : char.ToLowerInvariant((char)command.VirtualKey)).ToString(),
                >= 48 and <= 57 => ((char)command.VirtualKey).ToString(),
                >= 96 and <= 105 => ((char)('0' + command.VirtualKey - 96)).ToString(),
                13 => "\n", 32 => " ", 9 => "    ", 190 => ".", 188 => ",", 189 => "-", 186 => "ñ",
                _ => string.Empty
            };
            if (value.Length == 0) return;
            if (_selectAll) { _notes = string.Empty; _selectAll = false; }
            if (_notes.Length < 1500) _notes += value;
        }
    }

    public void SetClipboard(string text)
    {
        lock (_gate)
        {
            _notes = text[..Math.Min(text.Length, 1500)];
            _application = "Notas";
            _windowVisible = true;
            Toast("Texto de ejemplo pegado en Notas");
            Log("Portapapeles de demostración probado");
        }
    }

    public async Task SendChatAsync(string text)
    {
        try
        {
            await Task.Delay(650, _cancellation.Token).ConfigureAwait(false);
            ChatReceived?.Invoke(new ChatMessage("Lucía · asistente simulado", "Mensaje recibido en la PC de prueba. Puedes seguir probando el escritorio, F11 o el envío de un archivo de ejemplo.", DateTimeOffset.UtcNow));
            lock (_gate) Log("Mensaje de chat recibido");
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
    }

    public async Task SimulateTransferAsync(string name)
    {
        try
        {
            for (var progress = 0; progress <= 100; progress += 20)
            {
                _cancellation.Token.ThrowIfCancellationRequested();
                lock (_gate) Toast($"DEMO · recibiendo {name} · {progress} %");
                StatusChanged?.Invoke($"DEMO · transferencia simulada: {name} · {progress} %");
                await Task.Delay(160, _cancellation.Token).ConfigureAwait(false);
            }
            lock (_gate)
            {
                _files.Add(name);
                _scrolls = -Math.Max(0, _files.Count - 4);
                _receivedItems++;
                _application = "Archivos";
                _windowVisible = true;
                Toast("Transferencia simulada completada. Revisa Archivos.");
                Log($"Transferencia simulada: {name}");
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
    }

    public async Task RestartAsync()
    {
        try
        {
            lock (_gate) { _restartUntil = DateTime.UtcNow.AddSeconds(2); _dragOffset = null; }
            StatusChanged?.Invoke("DEMO · reinicio y reconexión simulados; tu PC sigue funcionando.");
            await Task.Delay(2200, _cancellation.Token).ConfigureAwait(false);
            lock (_gate)
            {
                _application = "Inicio";
                _windowVisible = true;
                Toast("PC de prueba reiniciada. Sesión de demostración reconectada.");
                Log("Reinicio simulado completado");
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
    }

    private async Task RenderLoopAsync()
    {
        try
        {
            var telemetryAt = Stopwatch.StartNew();
            while (!_cancellation.IsCancellationRequested)
            {
                var started = Stopwatch.GetTimestamp();
                byte[] frame;
                PerformanceTelemetryMessage telemetry;
                int interval;
                lock (_gate)
                {
                    var fps = _mode switch { PerformanceMode.Responsive => 24, PerformanceMode.Efficiency => 8, _ => 15 };
                    var latency = _network switch { DemoNetworkCondition.Slow => 180, DemoNetworkCondition.Unstable => 280 + (int)(Math.Sin(Environment.TickCount64 / 900d) * 140), _ => 24 };
                    if (_network != DemoNetworkCondition.Fast) fps = Math.Min(fps, _network == DemoNetworkCondition.Slow ? 10 : 6);
                    var quality = _mode == PerformanceMode.Balanced ? 74 : 57;
                    interval = 1000 / fps;
                    frame = RenderJpeg(quality);
                    telemetry = new(_mode, latency, fps, quality, Width, Height);
                }
                FrameReceived?.Invoke(frame);
                if (telemetryAt.ElapsedMilliseconds >= 650)
                {
                    TelemetryReceived?.Invoke(telemetry);
                    telemetryAt.Restart();
                }
                var remaining = interval - (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                await Task.Delay(Math.Max(1, remaining), _cancellation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
    }

    private byte[] RenderJpeg(int quality)
    {
        using var bitmap = new Bitmap(Width, Height);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var wallpaper = new LinearGradientBrush(new Rectangle(0, 0, Width, Height), Color.FromArgb(224, 236, 229), Color.FromArgb(185, 205, 219), 30);
        g.FillRectangle(wallpaper, 0, 0, Width, Height);
        Fill(g, "#FFFFFF", 0, 0, Width, 74);
        Text(g, "GallineroDesk", 28, 19, 22, "#37352F", true);
        Text(g, $"PC de prueba  /  {(_displayId == "demo-main" ? "Monitor 1" : "Monitor 2")}", 245, 23, 16, "#787774");
        Fill(g, "#FFF1D6", 1100, 17, 310, 39);
        Text(g, "DEMOSTRACIÓN · SIN OTRA PC", 1118, 27, 13, "#8D5D14", true);
        string[] apps = ["Inicio", "Notas", "Archivos", "Actividad"];
        string[] symbols = ["⌂", "T", "▤", "↗"];
        for (var i = 0; i < apps.Length; i++)
        {
            Fill(g, _application == apps[i] && _windowVisible ? "#FFFFFF" : "#EDF2EF", 30, 150 + i * 96, 145, 78);
            Text(g, symbols[i], 49, 166 + i * 96, 23, "#2383E2", true);
            Text(g, apps[i], 87, 175 + i * 96, 14, "#37352F", true);
        }
        Text(g, "Tu espacio para probar", 218, 660, 37, "#F3F7F4", true);
        Text(g, "Mueve ventanas, escribe y explora con tranquilidad.", 220, 712, 17, "#F3F7F4");
        if (_windowVisible) DrawWindow(g);
        if (DateTime.UtcNow < _toastUntil)
        {
            Fill(g, "#FFFFFF", 300, Height - 115, 900, 42);
            Text(g, _toast, 318, Height - 103, 14, "#37352F");
        }
        Fill(g, "#F7F7F5", 0, Height - 60, Width, 60);
        Text(g, "▣  Inicio", 28, Height - 40, 16, "#37352F", true);
        Text(g, $"Clics {_clicks}    Rueda {_scrolls}    Ratón {_pointer.X}, {_pointer.Y}", 260, Height - 39, 14, "#57564F");
        Text(g, "F11 pantalla completa · Esc salir", 1010, Height - 39, 14, "#57564F");
        if (DateTime.UtcNow < _restartUntil)
        {
            g.Clear(Color.FromArgb(35, 46, 58));
            Text(g, "Reiniciando PC de prueba…", 435, 350, 32, "#FFFFFF", true);
            Text(g, "Simulación: tu equipo no se reinicia.", 480, 410, 18, "#D4E1EC");
        }
        using var pointerBrush = new SolidBrush(Color.FromArgb(35, 131, 226));
        Point[] cursor = [_pointer, new(_pointer.X + 4, _pointer.Y + 24), new(_pointer.X + 11, _pointer.Y + 16), new(_pointer.X + 22, _pointer.Y + 15)];
        g.FillPolygon(pointerBrush, cursor);
        g.DrawPolygon(Pens.White, cursor);
        using var memory = new MemoryStream();
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
        bitmap.Save(memory, ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid), parameters);
        return memory.ToArray();
    }

    private void DrawWindow(Graphics g)
    {
        var x = _windowX;
        var y = _windowY;
        Fill(g, "#AAB9B4", x + 7, y + 9, 840, 476);
        Fill(g, "#FFFFFF", x, y, 840, 476);
        Fill(g, "#F7F7F5", x, y, 840, 48);
        Text(g, $"{_application}  ·  PC de prueba", x + 22, y + 15, 15, "#37352F", true);
        Text(g, "×", x + 805, y + 8, 24, "#787774");
        var saved = g.Save();
        g.SetClip(new Rectangle(x + 15, y + 52, 810, 410));
        if (_application == "Notas")
        {
            Text(g, "Notas de la sesión", x + 32, y + 70, 27, "#37352F", true);
            Text(g, "Haz clic en esta ventana y escribe · Ctrl+A selecciona todo", x + 32, y + 112, 13, "#787774");
            Fill(g, _selectAll ? "#DCECFB" : "#FBFBFA", x + 32, y + 150, 776, 245);
            using var font = new Font("Segoe UI", 17, FontStyle.Regular, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Color.FromArgb(55, 53, 47));
            g.DrawString(_notes + "|", font, brush, new RectangleF(x + 48, y + 166, 738, 218));
            Text(g, $"{_notes.Length} caracteres · contenido temporal", x + 32, y + 420, 13, "#787774");
        }
        else if (_application == "Archivos")
        {
            Text(g, "Archivos de ejemplo", x + 32, y + 70, 27, "#37352F", true);
            Text(g, "Carpeta ficticia · no contiene archivos de tu computadora", x + 32, y + 112, 13, "#787774");
            var offset = Math.Clamp(-_scrolls, 0, Math.Max(0, _files.Count - 4));
            foreach (var (file, index) in _files.Skip(offset).Take(4).Select((file, index) => (file, index)))
            {
                Fill(g, index % 2 == 0 ? "#F7F7F5" : "#FFFFFF", x + 32, y + 150 + index * 43, 776, 40);
                Text(g, "▤  " + file, x + 47, y + 162 + index * 43, 15, "#57564F");
            }
            Button(g, "Crear archivo de prueba", x + 32, y + 340);
        }
        else if (_application == "Actividad")
        {
            Text(g, "Actividad de esta demo", x + 32, y + 70, 27, "#37352F", true);
            Text(g, "Comprueba qué recibe el equipo simulado", x + 32, y + 112, 13, "#787774");
            foreach (var (entry, index) in _events.TakeLast(7).Reverse().Select((entry, index) => (entry, index)))
                Text(g, "•  " + entry, x + 32, y + 159 + index * 35, 15, "#57564F");
        }
        else
        {
            Text(g, "Bienvenido a tu equipo de prueba", x + 32, y + 73, 29, "#37352F", true);
            Text(g, "Explora el control remoto sin necesitar otra computadora.", x + 32, y + 120, 16, "#787774");
            string[] steps = ["1   Arrastra esta barra superior para mover la ventana.", "2   Abre Notas para probar clics y teclado.", "3   Cambia de monitor o de perfil en GallineroDesk.", "4   Prueba el chat y el archivo de ejemplo desde la barra demo."];
            for (var i = 0; i < steps.Length; i++) Text(g, steps[i], x + 32, y + 180 + i * 35, 16, "#57564F");
            Button(g, "Probar escritura →", x + 32, y + 340);
            Text(g, "La red, el equipo remoto y sus cifras son simulados.", x + 32, y + 421, 13, "#8D5D14");
        }
        g.Restore(saved);
    }

    private static void Button(Graphics g, string text, int x, int y)
    {
        Fill(g, "#2383E2", x, y, 255, 43);
        Text(g, text, x + 17, y + 13, 15, "#FFFFFF", true);
    }
    private static void Fill(Graphics g, string color, int x, int y, int width, int height)
    {
        using var brush = new SolidBrush(ColorTranslator.FromHtml(color));
        g.FillRectangle(brush, x, y, width, height);
    }
    private static void Text(Graphics g, string text, int x, int y, int size, string color, bool bold = false)
    {
        using var font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(ColorTranslator.FromHtml(color));
        g.DrawString(text, font, brush, x, y);
    }
    private void Toast(string text) { _toast = text; _toastUntil = DateTime.UtcNow.AddSeconds(5); }
    private void Log(string text) { _events.Add(text); if (_events.Count > 30) _events.RemoveAt(0); }

    public async ValueTask DisposeAsync()
    {
        _cancellation.Cancel();
        if (_loop is not null) await _loop.ConfigureAwait(false);
        _cancellation.Dispose();
    }
}
